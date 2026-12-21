using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using Outlook = Microsoft.Office.Interop.Outlook;

namespace ProFlowOutlookAddIn
{
    public partial class ThisAddIn
    {
        private const string PR_SMTP_ADDRESS = "http://schemas.microsoft.com/mapi/proptag/0x39FE001F";

        private const string AgentOutlookUrl = "http://localhost:3555/outlook";
        private const string AgentSystemUrl = "http://localhost:3555/system";
        private const string AgentToken = "c3RhdGljX3Rva2VuX2Zvcl93ZWJzZXJ2ZXI";

        private const int AgentTimeoutMs = 10000;
        private const int PolicyTimeoutMs = 2000;
        private const int QueuedTimeoutMs = 30000;
        private const int HeartbeatIntervalMs = 30000;

        // policy.json — oxirgi ma'lum /system javobi; queue\ — agent o'chiq paytda bloklangan xatlar.
        private static readonly string AddInDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProFlowOutlook");
        private static readonly string PolicyCachePath = Path.Combine(AddInDataDir, "policy.json");
        private static readonly string OfflineQueueDir = Path.Combine(AddInDataDir, "queue");

        private static readonly object PolicyCacheLock = new object();

        // static — aks holda GC timer'ni yig'ib yuboradi.
        private static System.Threading.Timer _heartbeatTimer;

        // 1 — navbat yuborilmoqda (bitta fayl ikki marta ketmasin).
        private static int _flushRunning;

        private void ThisAddIn_Startup(object sender, System.EventArgs e)
        {
            Application.ItemSend += Application_ItemSend;

            // Darhol va har 30 s: policy keshi yangilanadi, agent qaytgan bo'lsa navbat yuboriladi.
            _heartbeatTimer = new System.Threading.Timer(_ => FetchPolicy(), null, 0, HeartbeatIntervalMs);
        }

        // UI oqimida ishlaydi: bu yerda kutilgan har soniya — Outlook qotgan soniya.
        private void Application_ItemSend(object Item, ref bool Cancel)
        {
            Outlook.MailItem mail = Item as Outlook.MailItem;
            if (mail == null) return;

            bool agentAlive = FetchPolicy();
            AgentPolicy policy = LoadCachedPolicy();

            // Outlook nazorati o'chirilgan (/system: "outlook": false) — xat tekshirilmaydi, agentga ham ketmaydi.
            if (!policy.Outlook) return;

            OutlookMailPayload payload = null;
            if (agentAlive)
            {
                payload = BuildPayload(mail, policy);
                AgentReply reply = AskAgent(payload);
                if (!reply.AgentUnreachable)
                {
                    if (reply.Block)
                    {
                        Cancel = true;
                        ShowBlocked(policy);
                    }
                    return;
                }
            }

            // Agent yo'q: qarorni keshdagi isBlockIfOffline beradi.
            if (!policy.IsBlockIfOffline) return;

            if (payload == null) payload = BuildPayload(mail, policy);

            // reason navbat faylida qoladi (serverga ketadi), foydalanuvchiga ko'rsatilmaydi.
            QueueOffline(payload, "DLP agent is unavailable (blocked while offline)");
            Cancel = true;
            ShowBlocked(policy);
        }

        private OutlookMailPayload BuildPayload(Outlook.MailItem mail, AgentPolicy policy)
        {
            var to = new List<string>();
            var cc = new List<string>();
            var bcc = new List<string>();

            foreach (Outlook.Recipient recipient in mail.Recipients)
            {
                string address = recipient.Address ?? recipient.Name ?? "";
                if (recipient.Type == (int)Outlook.OlMailRecipientType.olCC) cc.Add(address);
                else if (recipient.Type == (int)Outlook.OlMailRecipientType.olBCC) bcc.Add(address);
                else to.Add(address);
            }

            return new OutlookMailPayload
            {
                Sender = GetSender(mail),
                Recipients = "to(" + string.Join("; ", to) + "); cc(" + string.Join("; ", cc) + "); bcc(" + string.Join("; ", bcc) + ")",
                Subject = mail.Subject ?? "",
                Body = mail.Body ?? "",
                Attachments = CollectAttachments(mail, policy),
            };
        }

        // Foydalanuvchiga agentning blockMessage'i ko'rsatiladi (reason emas).
        // blockMessage bo'sh bo'lsa — umumiy inglizcha matn, blok sababi (maxfiylik, DLP) aytilmaydi.
        private const string FallbackBlockMessage = "Your message could not be sent. Please contact your administrator.";

        private static void ShowBlocked(AgentPolicy policy)
        {
            string message = string.IsNullOrWhiteSpace(policy.BlockMessage) ? FallbackBlockMessage : policy.BlockMessage;

            System.Windows.Forms.MessageBox.Show(
                message,
                "Message not sent",
                System.Windows.Forms.MessageBoxButtons.OK,
                System.Windows.Forms.MessageBoxIcon.Warning);
        }

        // Outlook ilova baytlarini faqat SaveAsFile orqali beradi: vaqtinchalik fayl -> baytlar -> o'chirish.
        private List<AttachmentPayload> CollectAttachments(Outlook.MailItem mail, AgentPolicy policy)
        {
            var result = new List<AttachmentPayload>();
            HashSet<string> checkedExtensions = ParseExtensions(policy.Extensions);

            for (int i = 1; i <= mail.Attachments.Count; i++)
            {
                Outlook.Attachment attachment = mail.Attachments[i];

                // olOLE — xatga joylangan obyekt, faylga saqlab bo'lmaydi.
                if (attachment.Type == Outlook.OlAttachmentType.olOLE) continue;

                // Faqat agentning extensions ro'yxatidagi fayllar tekshiriladi (bo'sh ro'yxat — hammasi).
                if (checkedExtensions.Count > 0 && !checkedExtensions.Contains(GetExtension(SafeGet(() => attachment.FileName))))
                    continue;

                string tempPath = Path.Combine(Path.GetTempPath(), "proflow-att-" + Guid.NewGuid().ToString("N"));
                try
                {
                    attachment.SaveAsFile(tempPath);
                    result.Add(new AttachmentPayload
                    {
                        Name = attachment.FileName,
                        ContentBase64 = Convert.ToBase64String(File.ReadAllBytes(tempPath)),
                    });
                }
                catch { }
                finally
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }

            return result;
        }

        // "pdf, .Docx" -> {pdf, docx}, katta-kichik harf farqsiz.
        private static HashSet<string> ParseExtensions(string extensions)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(extensions)) return set;

            foreach (string part in extensions.Split(','))
            {
                string ext = part.Trim().TrimStart('.');
                if (ext.Length > 0) set.Add(ext);
            }
            return set;
        }

        // Path.GetExtension ishlatilmaydi: .NET Framework'da nomda taqiqlangan belgi bo'lsa exception tashlaydi.
        private static string GetExtension(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return "";
            int dot = fileName.LastIndexOf('.');
            return dot >= 0 ? fileName.Substring(dot + 1) : "";
        }

        private string GetSender(Outlook.MailItem mail)
        {
            Outlook.Account account = mail.SendUsingAccount ?? Application.Session.Accounts[1];
            return GetAccountEmail(account);
        }

        // Outlook.com'da SmtpAddress ichki "outlook_<hex>@outlook.com" bo'lishi mumkin — bir nechta manba sinaladi.
        private string GetAccountEmail(Outlook.Account account)
        {
            string accountEmail = SafeGet(() => account.SmtpAddress);
            if (IsRealEmail(accountEmail)) return accountEmail;

            string displayName = SafeGet(() => account.DisplayName);
            if (IsRealEmail(displayName)) return displayName;

            string currentUserEmail = SafeGet(() => GetRecipientEmail(account.CurrentUser));
            if (IsRealEmail(currentUserEmail)) return currentUserEmail;

            return accountEmail ?? displayName ?? "";
        }

        private string GetRecipientEmail(Outlook.Recipient recipient)
        {
            Outlook.AddressEntry addressEntry = SafeGet(() => recipient.AddressEntry);

            if (addressEntry != null && addressEntry.Type == "SMTP")
                return recipient.Address;

            string recipientEmail = SafeGet(() => recipient.PropertyAccessor.GetProperty(PR_SMTP_ADDRESS) as string);
            if (IsRealEmail(recipientEmail)) return recipientEmail;

            if (addressEntry != null)
            {
                // Outlook.com'da haqiqiy email Recipient'da emas, AddressEntry'da.
                string entryEmail = SafeGet(() => addressEntry.PropertyAccessor.GetProperty(PR_SMTP_ADDRESS) as string);
                if (IsRealEmail(entryEmail)) return entryEmail;

                string exchangeUserEmail = SafeGet(() => addressEntry.GetExchangeUser()?.PrimarySmtpAddress);
                if (IsEmail(exchangeUserEmail)) return exchangeUserEmail;

                string distributionListEmail = SafeGet(() => addressEntry.GetExchangeDistributionList()?.PrimarySmtpAddress);
                if (IsEmail(distributionListEmail)) return distributionListEmail;
            }

            return recipient.Address ?? recipient.Name ?? "";
        }

        // POST /outlook -> {block, reason}.
        private AgentReply AskAgent(OutlookMailPayload payload)
        {
            try
            {
                HttpWebRequest http = CreateRequest(AgentOutlookUrl, "POST", AgentTimeoutMs);
                WriteJson(http, JsonConvert.SerializeObject(payload));

                using (WebResponse response = http.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    return JsonConvert.DeserializeObject<AgentReply>(reader.ReadToEnd()) ?? new AgentReply();
                }
            }
            catch (WebException ex) when (ex.Status == WebExceptionStatus.ConnectFailure)
            {
                // Xat agentga yetmadi — offline yo'l. Timeout bu yerga kirmaydi: agent xatni olgan
                // bo'lishi mumkin, navbatga qo'ysak serverga ikki marta ketardi.
                return new AgentReply { AgentUnreachable = true };
            }
            catch
            {
                // Fail-open: timeout yoki 4xx/5xx — xat ketadi.
                return new AgentReply();
            }
        }

        // GET /system. true — agent tirik (har qanday HTTP javob, 401/500 ham).
        // 3555 yopiq bo'lsa 2 s ichida "ConnectFailure" emas "Timeout" chiqadi — javob yo'qning har turi "agent yo'q".
        private static bool FetchPolicy()
        {
            WebResponse response;
            try
            {
                response = CreateRequest(AgentSystemUrl, "GET", PolicyTimeoutMs).GetResponse();
            }
            catch (WebException ex) when (ex.Response != null)
            {
                response = ex.Response;
            }
            catch
            {
                return false;
            }

            System.Threading.Tasks.Task.Run(() => FlushQueue());

            try
            {
                using (response)
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    // Real /system: {"blockMessage","isBlockIfOffline","whatsapp","telegram","outlook","extensions"}.
                    // isBlockIfOffline kelmasa (401, 500, boshqa shakl) kesh yozilmaydi — eski to'g'ri qiymat qoladi.
                    JObject json = JObject.Parse(reader.ReadToEnd());
                    JToken flag = json["isBlockIfOffline"];
                    if (flag != null && flag.Type == JTokenType.Boolean)
                        SaveCachedPolicy(json.ToObject<AgentPolicy>());
                }
            }
            catch { }

            return true;
        }

        private static HttpWebRequest CreateRequest(string url, string method, int timeoutMs)
        {
            var http = (HttpWebRequest)WebRequest.Create(url);
            http.Method = method;
            http.Headers["Authorization"] = "Bearer " + AgentToken;
            http.Timeout = timeoutMs;
            http.ReadWriteTimeout = timeoutMs;
            http.Proxy = null;
            return http;
        }

        private static void WriteJson(HttpWebRequest http, string json)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            http.ContentType = "application/json; charset=utf-8";
            http.ContentLength = bytes.Length;
            using (Stream stream = http.GetRequestStream())
                stream.Write(bytes, 0, bytes.Length);
        }

        // Heartbeat (fon oqimi) va ItemSend bir vaqtda yozishi/o'qishi mumkin.
        private static void SaveCachedPolicy(AgentPolicy policy)
        {
            lock (PolicyCacheLock)
            {
                Directory.CreateDirectory(AddInDataDir);
                File.WriteAllText(PolicyCachePath, JsonConvert.SerializeObject(policy));
            }
        }

        // Kesh yo'q yoki buzilgan — default: nazorat yoqilgan, offline blok yo'q (xat ketadi).
        // Eski {"blockMode":...} kesh ham default bo'ladi — agent birinchi javob berganda yangilanadi.
        private static AgentPolicy LoadCachedPolicy()
        {
            try
            {
                lock (PolicyCacheLock)
                {
                    if (File.Exists(PolicyCachePath))
                        return JsonConvert.DeserializeObject<AgentPolicy>(File.ReadAllText(PolicyCachePath)) ?? new AgentPolicy();
                }
            }
            catch { }
            return new AgentPolicy();
        }

        // Fayl nomi vaqtdan boshlanadi: nom bo'yicha saralash = yuborilish tartibi.
        // .tmp -> .json: FlushQueue yarim yozilgan faylni olmasin.
        private static void QueueOffline(OutlookMailPayload payload, string reason)
        {
            try
            {
                JObject queued = JObject.FromObject(payload);
                queued["queued"] = true;
                queued["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                queued["reason"] = reason;

                Directory.CreateDirectory(OfflineQueueDir);
                string name = DateTime.Now.ToString("yyyyMMddHHmmssfff") + "_" + Guid.NewGuid().ToString("N");
                string tempPath = Path.Combine(OfflineQueueDir, name + ".tmp");
                File.WriteAllText(tempPath, queued.ToString(Formatting.None));
                File.Move(tempPath, Path.Combine(OfflineQueueDir, name + ".json"));
            }
            catch { }
        }

        // Navbatdagi xatlar eskisidan boshlab /outlook ga ketadi ("queued": true — agent qaror bermaydi, faqat serverga yozadi).
        private static void FlushQueue()
        {
            if (System.Threading.Interlocked.Exchange(ref _flushRunning, 1) == 1) return;
            try
            {
                if (!Directory.Exists(OfflineQueueDir)) return;

                string[] files = Directory.GetFiles(OfflineQueueDir, "*.json");
                Array.Sort(files, StringComparer.Ordinal);

                foreach (string file in files)
                    if (!SendQueued(file)) break;
            }
            catch { }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _flushRunning, 0);
            }
        }

        // false — agent yo'q yoki xato: to'xtaymiz, qolganlari keyingi safar (tartib buzilmaydi).
        private static bool SendQueued(string file)
        {
            try
            {
                HttpWebRequest http = CreateRequest(AgentOutlookUrl, "POST", QueuedTimeoutMs);
                WriteJson(http, File.ReadAllText(file));
                http.GetResponse().Dispose();
                File.Delete(file);
                return true;
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse r && r.StatusCode == HttpStatusCode.BadRequest)
            {
                // 400 — fayl buzuq: chetga olinadi, navbat tiqilib qolmasin.
                ex.Response.Dispose();
                File.Move(file, file + ".bad");
                return true;
            }
            catch
            {
                return false;
            }
        }

        // Nomlar agentdagi InjectorListener.OutlookMail bilan bir xil.
        private class OutlookMailPayload
        {
            [JsonProperty("sender")] public string Sender { get; set; }
            [JsonProperty("recipients")] public string Recipients { get; set; }
            [JsonProperty("subject")] public string Subject { get; set; }
            [JsonProperty("body")] public string Body { get; set; }
            [JsonProperty("attachments")] public List<AttachmentPayload> Attachments { get; set; }
        }

        private class AttachmentPayload
        {
            [JsonProperty("name")] public string Name { get; set; }
            [JsonProperty("contentBase64")] public string ContentBase64 { get; set; }
        }

        // GET /system javobi va policy.json keshi. Nomlar real agentdan — o'zgartirmang.
        private class AgentPolicy
        {
            [JsonProperty("isBlockIfOffline")] public bool IsBlockIfOffline { get; set; }
            // Kesh yo'q / maydon kelmasa true: nazorat yoqilgan deb hisoblanadi.
            [JsonProperty("outlook")] public bool Outlook { get; set; } = true;
            [JsonProperty("blockMessage")] public string BlockMessage { get; set; }
            [JsonProperty("extensions")] public string Extensions { get; set; }
        }

        private class AgentReply
        {
            [JsonProperty("block")] public bool Block { get; set; }
            [JsonProperty("reason")] public string Reason { get; set; }
            [JsonIgnore] public bool AgentUnreachable { get; set; }
        }

        // COM xususiyatlari kutilmaganda exception tashlaydi.
        private static T SafeGet<T>(Func<T> getter)
        {
            try { return getter(); }
            catch { return default(T); }
        }

        // Amaliy tekshiruv: bitta "@"; local qism 1..64, "."/".." chegaralari, maxsus belgisiz;
        // domen kamida 2 bo'lak (harf/raqam/"-"), TLD kamida 2 belgi va faqat raqam emas.
        private static bool IsEmail(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 254) return false;

            int at = s.IndexOf('@');
            if (at <= 0 || at != s.LastIndexOf('@')) return false;

            return IsValidLocalPart(s.Substring(0, at)) && IsValidDomain(s.Substring(at + 1));
        }

        private static bool IsValidLocalPart(string local)
        {
            if (local.Length == 0 || local.Length > 64) return false;
            if (local[0] == '.' || local[local.Length - 1] == '.' || local.Contains("..")) return false;

            foreach (char c in local)
            {
                if (c <= ' ' || c > '~') return false;
                if ("()<>[]:;,\\\"".IndexOf(c) >= 0) return false;
            }
            return true;
        }

        private static bool IsValidDomain(string domain)
        {
            if (domain.Length == 0 || domain.Length > 253) return false;

            string[] labels = domain.Split('.');
            if (labels.Length < 2) return false;

            foreach (string label in labels)
            {
                if (label.Length == 0 || label.Length > 63) return false;
                if (label[0] == '-' || label[label.Length - 1] == '-') return false;

                foreach (char c in label)
                {
                    bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-';
                    if (!ok) return false;
                }
            }

            string tld = labels[labels.Length - 1];
            if (tld.Length < 2) return false;

            foreach (char c in tld)
                if (c < '0' || c > '9') return true;
            return false;
        }

        private static bool IsInternalOutlookAddress(string s)
        {
            return s != null
                && s.StartsWith("outlook_", StringComparison.OrdinalIgnoreCase)
                && s.EndsWith("@outlook.com", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsRealEmail(string s)
        {
            return IsEmail(s) && !IsInternalOutlookAddress(s);
        }

        private void ThisAddIn_Shutdown(object sender, System.EventArgs e)
        {
        }

        #region VSTO generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InternalStartup()
        {
            this.Startup += new System.EventHandler(ThisAddIn_Startup);
            this.Shutdown += new System.EventHandler(ThisAddIn_Shutdown);
        }

        #endregion
    }
}
