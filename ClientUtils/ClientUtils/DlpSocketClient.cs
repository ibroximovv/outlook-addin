using System.Net.WebSockets;
using System.Text;
using ClientUtils.Auth;
using CommonUtils;
using CommonUtils.Db;
using Newtonsoft.Json.Linq;

namespace ClientUtils;

/// <summary>
/// Real: ClientUtils/DlpSocketClient.cs — o'zimiz yozgan Socket.IO klienti (EIO=4, faqat websocket transporti),
/// wss://&lt;server&gt;:3503, TLS + SPKI pinning (REST bilan bir xil sertifikat). JWT URL'da emas, CONNECT paketida.
/// Server shu kanal orqali buyruq yuboradi (polytic, cleanAgent, cmd, getLog, remoteAgent, getWebcam, UsbDeviceAdd),
/// agent har biriga cmd_response bilan javob beradi; trafik SocketLog jadvaliga yoziladi (serverga ketmaydi).
/// Dashboard'dagi "online" belgisi shu ulanishga bog'liq — REST faqat "Last connection" ni yangilaydi
/// (alpha'da tekshirilgan, 2026-12-21).
/// Mock: faqat ulanish — handshake, ping/pong, uzilishni sezish. Buyruqlar bajarilmaydi va ularga javob berilmaydi,
/// faqat nomi logga yoziladi. SocketLog jadvali yo'q: ulanish/uzilish Log jadvaliga va konsolga chiqadi.
///
/// Kadrlar (Engine.IO paket turi + Socket.IO paket turi):
///   server -> 0{"sid","pingInterval","pingTimeout"}   Engine.IO OPEN
///   klient -> 40{"token":"..."}                       Socket.IO CONNECT ("/" namespace) + JWT
///   server -> 40{"sid":"..."}                         CONNECT qabul qilindi — agent online
///   server -> 44{"message":"Unauthorized",...}        CONNECT rad etildi (token yo'q yoki eskirgan)
///   server -> 2      klient -> 3                      ping / pong (server har pingInterval da, alpha'da 25 s)
///   server -> 42["event",data]                        EVENT (buyruq)
///   ikkalasi -> 41                                    DISCONNECT
/// </summary>
public class DlpSocketClient
{
    // WS ulanish + OPEN + CONNECT javobi shu vaqtga sig'masa — ulanmadi deb hisoblanadi (aks holda sikl osilib qoladi).
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    // Joriy ulanish. Har ConnectAsync yangisini yaratadi; fon oqimi (ReceiveLoop) o'z ulanishini parametr orqali oladi.
    private ClientWebSocket _ws;
    private CancellationTokenSource _cts;
    // WebSocket'da bir vaqtda faqat bitta SendAsync bo'lishi mumkin (pong va disconnect to'qnashmasin).
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private volatile bool _connected;

    // MainSender har siklda tekshiradi: false bo'lsa qayta ulaydi.
    public bool IsConnected => _connected;

    // Server tokenni rad etdi (44 Unauthorized) — REST'dagi 401 kabi: token tozalanadi, qayta ro'yxatdan o'tiladi.
    public event Action Unauthorized;

    public async Task<bool> ConnectAsync(string host, string token)
    {
        Close(graceful: false); // eski ulanish qolgan bo'lsa

        var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = CertificatePinning.ValidateSocket;
        var cts = new CancellationTokenSource();
        _ws = ws;
        _cts = cts;
        var url = $"wss://{host}:{AgentInfo.SocketPort}/socket.io/?EIO=4&transport=websocket";

        try
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            handshake.CancelAfter(HandshakeTimeout);

            await ws.ConnectAsync(new Uri(url), handshake.Token);

            // 1. Engine.IO OPEN — server ping oralig'ini aytadi.
            var open = await ReceiveTextAsync(ws, handshake.Token);
            if (open == null || !open.StartsWith('0'))
                throw new Exception($"OPEN paket kelmadi: {DB.Trim(open, 100)}");
            var o = JObject.Parse(open.Substring(1));
            // Shuncha vaqt serverdan hech narsa (ping ham) kelmasa — ulanish o'lgan (tarmoq uzilgan, TCP esa hali bilmaydi).
            var silence = TimeSpan.FromMilliseconds((o.Value<int?>("pingInterval") ?? 25000) + (o.Value<int?>("pingTimeout") ?? 20000));

            // 2. Socket.IO CONNECT + JWT.
            await SendAsync(ws, "40" + AgentAuth.SocketConnectPayload(token));
            var ack = await ReceiveTextAsync(ws, handshake.Token);

            if (ack != null && ack.StartsWith("44"))
            {
                // Masalan: 44{"message":"Unauthorized","data":"{\"content\":\"Invalid token\"}"} — tokenning o'zi logga tushmaydi.
                bool unauthorized = false;
                try { unauthorized = JObject.Parse(ack.Substring(2)).Value<string>("message") == "Unauthorized"; } catch { }
                DB.WriteLog($"Socket.IO: server ulanishni rad etdi — {DB.Trim(ack.Substring(2), 200)}");
                Close(graceful: false);
                if (unauthorized) Unauthorized?.Invoke();
                return false;
            }
            if (ack == null || !ack.StartsWith("40"))
                throw new Exception($"CONNECT javobi kutilmagan: {DB.Trim(ack, 100)}");

            string sid = null;
            try { sid = JObject.Parse(ack.Substring(2)).Value<string>("sid"); } catch { }

            _connected = true;
            DB.Event($"Socket.IO ulandi: {host}:{AgentInfo.SocketPort} (sid={sid}) — dashboard'da agent online.");
            _ = Task.Run(() => ReceiveLoop(ws, cts.Token, silence));
            return true;
        }
        catch (Exception ex)
        {
            // Agent to'xtatilayotgan bo'lsa (Disconnect cts'ni bekor qilgan) — bu xato emas.
            bool stopping = cts.IsCancellationRequested && !ReferenceEquals(_ws, ws);
            Close(graceful: false);
            if (!stopping)
            {
                var why = ex is OperationCanceledException ? $"{HandshakeTimeout.TotalSeconds:0} s ichida javob kelmadi" : ex.Message;
                DB.WriteError("DlpSocketClient.Connect", $"Socket.IO ulanmadi ({url}): {why} — keyingi siklda qayta urinamiz.");
            }
            return false;
        }
    }

    // Fon oqimi: ping'ga pong qaytaradi, buyruqlarni logga yozadi va uzilishni sezadi.
    private async Task ReceiveLoop(ClientWebSocket ws, CancellationToken ct, TimeSpan silence)
    {
        string reason = "server ulanishni yopdi";
        try
        {
            while (!ct.IsCancellationRequested)
            {
                string msg;
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    wait.CancelAfter(silence);
                    try
                    {
                        msg = await ReceiveTextAsync(ws, wait.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        reason = $"serverdan {silence.TotalSeconds:0} s davomida ping kelmadi";
                        break;
                    }
                }

                if (msg == null) break;                                  // WS Close kadri
                if (msg == "2") { await SendAsync(ws, "3"); continue; }  // ping -> pong (javob bo'lmasa server uzadi)
                if (msg == "1" || msg.StartsWith("41")) { reason = "server DISCONNECT yubordi"; break; }
                if (msg.StartsWith("42")) LogCommand(msg);
                // Qolganlari (6 noop va h.k.) mockda kerak emas.
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            reason = ex.Message;
        }
        catch
        {
            // ct bekor qilingan — ulanishni o'zimiz yopdik.
        }

        // O'zimiz yopgan bo'lsak yoki allaqachon yangi ulanish ochilgan bo'lsa — jim chiqamiz.
        if (ct.IsCancellationRequested || !ReferenceEquals(_ws, ws)) return;
        _connected = false;
        try { ws.Abort(); } catch { }
        DB.Event($"Socket.IO uzildi: {reason} — dashboard'da offline. Keyingi siklda qayta ulanadi.", blocked: true);
    }

    // Real: SocketController buyruqni bajaradi va cmd_response qaytaradi. Mock: faqat event nomi (ma'lumot logga tushmaydi).
    private static void LogCommand(string msg)
    {
        // 42["event",data] yoki ack id bilan: 42<id>["event",data]
        string evt = "?";
        try { evt = JArray.Parse(msg.Substring(msg.IndexOf('[')))[0]?.ToString(); } catch { }
        DB.WriteLog($"Socket.IO: serverdan '{evt}' buyrug'i keldi — mockda ishlanmaydi (javob yuborilmaydi).");
    }

    /// <summary>
    /// Agent to'xtaganda: serverga DISCONNECT (41) va WS close — dashboard darhol offline ko'rsatadi
    /// (aks holda server buni pong kelmay qolganda, ~45 s da sezadi). Jarayon o'ldirilsa OS TCP'ni yopadi — u ham darhol.
    /// </summary>
    public void Disconnect() => Close(graceful: true);

    private void Close(bool graceful)
    {
        var ws = _ws;
        var cts = _cts;
        bool wasConnected = _connected;
        // Avval joriy ulanishni "yo'q" qilamiz — ReceiveLoop buni ko'rib, uzilishni xato deb logga yozmaydi.
        _ws = null;
        _cts = null;
        _connected = false;
        if (ws == null) return;

        try
        {
            if (graceful && wasConnected && ws.State == WebSocketState.Open)
            {
                DB.WriteLog("Socket.IO yopilmoqda (agent to'xtatilmoqda) — dashboard'da offline bo'ladi.");
                // Ko'pi bilan 1 s: Program.Shutdown 1,5 s dan keyin jarayonni baribir tugatadi.
                Task.Run(async () =>
                {
                    await SendAsync(ws, "41");
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "agent stop", CancellationToken.None);
                }).Wait(TimeSpan.FromSeconds(1));
            }
        }
        catch
        {
            // Server allaqachon uzilgan bo'lishi mumkin — baribir quyida yopamiz.
        }
        finally
        {
            try { cts?.Cancel(); } catch { }
            try { ws.Abort(); ws.Dispose(); } catch { }
        }
    }

    // Xom matnli kadrni qulf ostida yuboradi.
    private async Task SendAsync(ClientWebSocket ws, string text)
    {
        await _sendLock.WaitAsync();
        try
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    // Bitta to'liq WS xabarini o'qiydi (bo'laklarga bo'lingan bo'lsa yig'adi); Close kelsa null.
    private static async Task<string> ReceiveTextAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buffer, ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, r.Count);
            if (r.EndOfMessage) return Encoding.UTF8.GetString(ms.ToArray());
        }
    }
}
