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

            OutgoingMail payload = null;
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

            QueueOffline(payload);
            Cancel = true;
            ShowBlocked(policy);
        }

        private OutgoingMail BuildPayload(Outlook.MailItem mail, AgentPolicy policy)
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

            string sender = GetSender(mail);
            int at = sender.LastIndexOf('@');

            // Har ilova ikki joyga tushadi: userData.Files (asl nom + Id) va multipart "files" qismi (Id + baytlar).
            var refs = new List<EmailFileRef>();
            var files = new List<MailFile>();
            foreach (var attachment in CollectAttachments(mail, policy))
            {
                string id = Guid.NewGuid().ToString("N");
                refs.Add(new EmailFileRef { OrginalName = attachment.Key, Id = id });
                files.Add(new MailFile { Id = id, Content = attachment.Value });
            }

            return new OutgoingMail
            {
                UserData = new EmailUserData
                {
                    // InvariantCulture: ba'zi madaniyatlarda vaqt ajratgichi ":" emas.
                    DateTime = DateTime.Now.ToString("dd-MM-yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                    // Add-in pochta serverini bilmaydi — mock agentdagi kabi yuboruvchi domeni va "smtp".
                    Host = at >= 0 ? sender.Substring(at + 1) : "",
                    Protocol = "smtp",
                    From = sender,
                    To = "to(" + string.Join("; ", to) + "); cc(" + string.Join("; ", cc) + "); bcc(" + string.Join("; ", bcc) + ")",
                    Subject = mail.Subject ?? "",
                    Message = mail.Body ?? "",
                    Files = refs,
                },
                Files = files,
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
        // Key — asl fayl nomi, Value — baytlar.
        private List<KeyValuePair<string, byte[]>> CollectAttachments(Outlook.MailItem mail, AgentPolicy policy)
        {
            var result = new List<KeyValuePair<string, byte[]>>();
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
                    string name = SafeGet(() => attachment.FileName);
                    result.Add(new KeyValuePair<string, byte[]>(
                        string.IsNullOrWhiteSpace(name) ? "attachment.bin" : name,
                        File.ReadAllBytes(tempPath)));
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

        // POST /outlook -> {"success":true,"block":...}. errors[] kelsa block yo'q — fail-open.
        private AgentReply AskAgent(OutgoingMail payload)
        {
            try
            {
                HttpWebRequest http = PostMail(payload, false, AgentTimeoutMs);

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

        // POST /outlook, multipart/form-data. isBlocked=false — qarorni server beradi; true — xat allaqachon bloklangan.
        private static HttpWebRequest PostMail(OutgoingMail mail, bool isBlocked, int timeoutMs)
        {
            HttpWebRequest http = CreateRequest(AgentOutlookUrl, "POST", timeoutMs);
            string boundary = "----proflow" + Guid.NewGuid().ToString("N");
            http.ContentType = "multipart/form-data; boundary=" + boundary;

            using (var body = new MemoryStream())
            {
                WriteField(body, boundary, "userData", JsonConvert.SerializeObject(mail.UserData));
                WriteField(body, boundary, "isBlocked", isBlocked ? "true" : "false");

                foreach (MailFile file in mail.Files ?? new List<MailFile>())
                {
                    WriteText(body, "--" + boundary + "\r\n"
                        + "Content-Disposition: form-data; name=\"files\"; filename=\"" + file.Id + "\"\r\n"
                        + "Content-Type: application/octet-stream\r\n\r\n");
                    byte[] content = file.Content ?? new byte[0];
                    body.Write(content, 0, content.Length);
                    WriteText(body, "\r\n");
                }

                WriteText(body, "--" + boundary + "--\r\n");

                http.ContentLength = body.Length;
                using (Stream stream = http.GetRequestStream())
                    body.WriteTo(stream);
            }
            return http;
        }

        // Multipart'da satr oxiri aynan "\r\n" bo'lishi shart.
        private static void WriteField(Stream s, string boundary, string name, string value)
        {
            WriteText(s, "--" + boundary + "\r\n"
                + "Content-Disposition: form-data; name=\"" + name + "\"\r\n\r\n"
                + value + "\r\n");
        }

        private static void WriteText(Stream s, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            s.Write(bytes, 0, bytes.Length);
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
        // Fayl: {"userData":{...},"files":[{"id","content"(base64)}]}. userData.DateTime — asl yuborish vaqti.
        private static void QueueOffline(OutgoingMail payload)
        {
            try
            {
                Directory.CreateDirectory(OfflineQueueDir);
                string name = DateTime.Now.ToString("yyyyMMddHHmmssfff") + "_" + Guid.NewGuid().ToString("N");
                string tempPath = Path.Combine(OfflineQueueDir, name + ".tmp");
                File.WriteAllText(tempPath, JsonConvert.SerializeObject(payload));
                File.Move(tempPath, Path.Combine(OfflineQueueDir, name + ".json"));
            }
            catch { }
        }

        // Navbatdagi xatlar eskisidan boshlab /outlook ga isBlocked=true bilan ketadi (qaror kerak emas, faqat hodisa yozuvi).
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
        // TAXMIN: real agent isBlocked=true ni "agent bloklagan xat" deb serverga yozadi — mentordan tekshiriladi.
        private static bool SendQueued(string file)
        {
            OutgoingMail mail;
            try { mail = JsonConvert.DeserializeObject<OutgoingMail>(File.ReadAllText(file)); }
            catch (JsonException) { mail = null; }
            catch { return false; }

            // Buzuq yoki eski formatdagi ({"sender",...}) fayl — chetga olinadi, navbat tiqilib qolmasin.
            if (mail == null || mail.UserData == null)
            {
                try { File.Move(file, file + ".bad"); } catch { }
                return true;
            }

            try
            {
                PostMail(mail, true, QueuedTimeoutMs).GetResponse().Dispose();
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

        // Real: agent /outlook ga kelgan multipart'ni backend'ga (/api/client/data/email) uzatadi, shuning uchun
        // add-in backend kontrakti shaklida yuboradi: userData (JSON) + isBlocked + files (filename = Files[].Id).
        // Shakl real agentning xato javoblaridan aniqlandi (errors[]: "must have required property 'userData'").
        // Mock: mock agentning InjectorListener'i hozircha JSON kutadi — u bilan bu format ishlamaydi.
        private class OutgoingMail
        {
            [JsonProperty("userData")] public EmailUserData UserData { get; set; }
            // Faqat navbat fayli uchun; multipart'da har biri alohida "files" qismi bo'lib ketadi.
            [JsonProperty("files")] public List<MailFile> Files { get; set; }
        }

        // Nomlar ProFlow/ServerContract.cs ("email") dan. "OrginalName" imlosi real kontraktdan — tuzatmang.
        private class EmailUserData
        {
            [JsonProperty("DateTime")] public string DateTime { get; set; }   // "dd-MM-yyyy HH:mm:ss"
            [JsonProperty("Host")] public string Host { get; set; }           // TAXMIN: yuboruvchi domeni
            [JsonProperty("Protocol")] public string Protocol { get; set; }   // TAXMIN: "smtp"
            [JsonProperty("From")] public string From { get; set; }
            [JsonProperty("To")] public string To { get; set; }
            [JsonProperty("Subject")] public string Subject { get; set; }
            [JsonProperty("Message")] public string Message { get; set; }
            [JsonProperty("Files")] public List<EmailFileRef> Files { get; set; }
        }

        private class EmailFileRef
        {
            [JsonProperty("OrginalName")] public string OrginalName { get; set; }
            [JsonProperty("Id")] public string Id { get; set; }
        }

        // Id — multipart filename (asl nom emas: kirill/maxsus belgilar muammo qilmasin). byte[] JSON'da base64 bo'ladi.
        private class MailFile
        {
            [JsonProperty("id")] public string Id { get; set; }
            [JsonProperty("content")] public byte[] Content { get; set; }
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
