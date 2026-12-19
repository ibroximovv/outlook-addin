using Newtonsoft.Json;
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
        private const string MapiPropTag = "http://schemas.microsoft.com/mapi/proptag/";
        private const string PR_SMTP_ADDRESS = MapiPropTag + "0x39FE001F";
        private const string AgentOutlookUrl = "http://localhost:3555/outlook";
        private const string AgentPolicyUrl = "http://localhost:3555/outlook/policy";
        private const string AgentQueuedUrl = "http://localhost:3555/outlook/queued";
        private const string AgentToken = "proflow-mock-injector-token";
        private const int AgentTimeoutMs = 10000;
        // Policy so'rovi faqat agentning xotirasidan o'qiydi (backend'ga bormaydi) — uzoq kutish shart emas.
        private const int PolicyTimeoutMs = 2000;
        // Navbatdagi xat agentga faqat DB'ga yoziladi (backend kutilmaydi), lekin ilovalar katta bo'lishi mumkin.
        private const int QueuedTimeoutMs = 30000;
        // Agent qaytganini sezish uchun navbat shu oraliqda tekshiriladi (navbat bo'sh bo'lsa — faqat papkaga qarash).
        private const int FlushIntervalMs = 30000;

        // Lokal xotira (foydalanuvchi profili): %LOCALAPPDATA%\ProFlowOutlook — policy keshi va offline navbat.
        // Add-in mustaqil mahsulot (ProFlowOutlook), agent papkalariga bog'lanmaydi.
        private static readonly string AddInDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProFlowOutlook");
        private static readonly string PolicyCachePath = Path.Combine(AddInDataDir, "policy.json");
        // Agent yo'qligida bloklangan xatlar: har xat — bitta <vaqt>_<guid>.json fayl (ilovalar base64 ichida).
        private static readonly string OfflineQueueDir = Path.Combine(AddInDataDir, "queue");

        private void ThisAddIn_Startup(object sender, System.EventArgs e)
        {
            Application.ItemSend += Application_ItemSend;

            // Policy fonda olinadi va keshlanadi — agent sekin javob bersa ham Outlook ochilishi qotmaydi.
            // FetchPolicy COM obyektlariga tegmaydi (faqat HTTP + fayl), shuning uchun fon oqimida xavfsiz.
            // Muvaffaqiyatli FetchPolicy o'zi navbatni yuborishni boshlaydi (StartFlush).
            System.Threading.Tasks.Task.Run(() => FetchPolicy());

            // Foydalanuvchi xat yubormasa ham agent qaytgani sezilsin — davriy tekshiruv (fon oqimi, COM'ga tegmaydi).
            _flushTimer = new System.Threading.Timer(_ => FlushQueue(), null, FlushIntervalMs, FlushIntervalMs);
        }

        // Timer static maydonda: aks holda GC uni yig'ib yuboradi va tekshiruv to'xtab qoladi.
        private static System.Threading.Timer _flushTimer;

        private void Application_ItemSend(object Item, ref bool Cancel)
        {
            Outlook.MailItem mail = Item as Outlook.MailItem;
            if (mail == null) return;

            // livePolicy == null — agent javob bermadi; unda diskdagi oxirgi ma'lum policy ishlatiladi.
            PolicyReply livePolicy = FetchPolicy();
            PolicyReply policy = livePolicy ?? LoadPolicyCache();
            bool agentOnline = livePolicy != null;

            // blockMode=false (yoki kesh ham yo'q) — tekshiruv yo'q: AskAgent chaqirilmaydi, xat darhol ketadi.
            // Shu sabab payload (ilovalar bilan) ham yig'ilmaydi.
            // blockMode=true bo'lsa — agent bor-yo'qligidan qat'i nazar davom etamiz: bor bo'lsa AskAgent,
            // yo'q bo'lsa (3555 yopiq) xat bloklanadi va navbatga yoziladi.
            if (policy == null || !policy.BlockMode) return;

            string sender = GetSender(mail);

            // Haqiqiy hisob faqat From uchun tekshiriladi; To/Cc/Bcc — Outlook yozgani o'zgarishsiz olinadi.
            List<string> to = new List<string>();
            List<string> cc = new List<string>();
            List<string> bcc = new List<string>();

            foreach (Outlook.Recipient recipient in mail.Recipients)
            {
                string address = recipient.Address ?? recipient.Name ?? "";

                if (recipient.Type == (int)Outlook.OlMailRecipientType.olCC) cc.Add(address);
                else if (recipient.Type == (int)Outlook.OlMailRecipientType.olBCC) bcc.Add(address);
                else to.Add(address);
            }

            // Shakl doim bir xil: to(a; b); cc(c); bcc()
            string recipients = "to(" + string.Join("; ", to) + "); "
                              + "cc(" + string.Join("; ", cc) + "); "
                              + "bcc(" + string.Join("; ", bcc) + ")";

            var payload = new OutlookMailPayload
            {
                Sender = sender,
                Recipients = recipients,
                Subject = mail.Subject ?? "",
                Body = mail.Body ?? "",
                Attachments = CollectAttachments(mail),
            };

            if (agentOnline)
            {
                AgentReply reply = AskAgent(payload);

                // Agent javob berdi (yoki timeout/xato — fail-open): uning qarori amal qiladi.
                if (!reply.AgentUnreachable)
                {
                    if (reply.Block)
                    {
                        Cancel = true;
                        ShowBlocked(reply.Reason);
                    }
                    return;
                }

                // Policy so'rovidan keyin agent yopilib qoldi — pastdagi offline yo'lga tushamiz.
            }

            // Agent yo'q (3555 yopiq) + blockMode=true: xat ketmaydi, lokal navbatga yoziladi.
            // Agent qaytganda FlushQueue navbatni fonda unga beradi, agent esa serverga yetkazadi.
            string reason = "DLP agent is unavailable (blocked while offline)";
            QueueOffline(payload, reason);
            Cancel = true;
            ShowBlocked(reason);
        }

        // Foydalanuvchiga ko'rinadigan oyna — matn ingliz tilida (agentdagi reason'lar kabi).
        private static void ShowBlocked(string reason)
        {
            System.Windows.Forms.MessageBox.Show(
                "Your message was not sent.\n\nReason: " + reason,
                "Message not sent",
                System.Windows.Forms.MessageBoxButtons.OK,
                System.Windows.Forms.MessageBoxIcon.Warning);
        }

        // Outlook ilova baytlarini faqat SaveAsFile orqali beradi: vaqtinchalik fayl -> baytlar -> fayl o'chiriladi.
        private List<AttachmentPayload> CollectAttachments(Outlook.MailItem mail)
        {
            var result = new List<AttachmentPayload>();

            for (int i = 1; i <= mail.Attachments.Count; i++)
            {
                Outlook.Attachment attachment = mail.Attachments[i];

                // olOLE — xat ichiga joylangan obyekt, fayl emas; SaveAsFile uni ishonchli saqlay olmaydi.
                if (attachment.Type == Outlook.OlAttachmentType.olOLE) continue;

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
                catch (Exception)
                {
                    // Bitta ilova o'qilmasa — qolganlari bilan davom etamiz.
                }
                finally
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }

            return result;
        }

        private string GetSender(Outlook.MailItem mail)
        {
            Outlook.Account account = mail.SendUsingAccount;
            if (account == null)
                account = Application.Session.Accounts[1];

            return GetAccountEmail(account);
        }

        private string GetAccountEmail(Outlook.Account account)
        {
            string accountEmail = SafeGet(() => account.SmtpAddress);
            if (IsRealEmail(accountEmail))
                return accountEmail;

            // Outlook hisobni default bo'yicha email bilan nomlaydi.
            string displayName = SafeGet(() => account.DisplayName);
            if (IsRealEmail(displayName))
                return displayName;

            string currentUserEmail = SafeGet(() => GetRecipientEmail(account.CurrentUser));
            if (IsRealEmail(currentUserEmail))
                return currentUserEmail;

            return accountEmail ?? displayName ?? "";
        }

        // Hisob egasining (From) haqiqiy emailini topadi.
        private string GetRecipientEmail(Outlook.Recipient recipient)
        {
            Outlook.AddressEntry addressEntry = SafeGet(() => recipient.AddressEntry);

            if (addressEntry != null && addressEntry.Type == "SMTP")
                return recipient.Address;

            string recipientEmail = SafeGet(() => recipient.PropertyAccessor.GetProperty(PR_SMTP_ADDRESS) as string);
            if (IsRealEmail(recipientEmail)) return recipientEmail;

            if (addressEntry != null)
            {
                // Outlook.com'da Recipient'da ichki outlook_... manzil, AddressEntry'da esa haqiqiy email bo'ladi.
                string entryEmail = SafeGet(() => addressEntry.PropertyAccessor.GetProperty(PR_SMTP_ADDRESS) as string);
                if (IsRealEmail(entryEmail)) return entryEmail;

                string exchangeUserEmail = SafeGet(() => addressEntry.GetExchangeUser()?.PrimarySmtpAddress);
                if (IsEmail(exchangeUserEmail)) return exchangeUserEmail;

                string distributionListEmail = SafeGet(() => addressEntry.GetExchangeDistributionList()?.PrimarySmtpAddress);
                if (IsEmail(distributionListEmail)) return distributionListEmail;
            }

            return recipient.Address ?? recipient.Name ?? "";
        }

        // Sinxron HttpWebRequest: HttpClient + .Result Outlook UI oqimida deadlock beradi.
        private AgentReply AskAgent(OutlookMailPayload payload)
        {
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(payload));

                var http = (HttpWebRequest)WebRequest.Create(AgentOutlookUrl);
                http.Method = "POST";
                http.ContentType = "application/json; charset=utf-8";
                http.Headers["Authorization"] = "Bearer " + AgentToken;
                http.Timeout = AgentTimeoutMs;
                http.ReadWriteTimeout = AgentTimeoutMs;
                http.Proxy = null;
                http.ContentLength = bytes.Length;

                using (Stream requestStream = http.GetRequestStream())
                {
                    requestStream.Write(bytes, 0, bytes.Length);
                }

                using (var response = (HttpWebResponse)http.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    AgentReply reply = JsonConvert.DeserializeObject<AgentReply>(reader.ReadToEnd());
                    return reply ?? Allow("empty reply from agent");
                }
            }
            catch (WebException ex) when (ex.Response == null && ex.Status == WebExceptionStatus.ConnectFailure)
            {
                // Agent umuman tinglamayapti (3555 yopiq) — xat agentga YETMADI. Chaqiruvchi buni offline deb biladi
                // va blockIfOffline bo'yicha qaror qiladi. Timeout bu yerga kirmaydi: unda agent xatni olgan
                // bo'lishi mumkin, navbatga qo'ysak ikki marta ketardi.
                AgentReply reply = Allow("agent unreachable: " + ex.Message);
                reply.AgentUnreachable = true;
                return reply;
            }
            catch (Exception ex)
            {
                // Fail-open: timeout yoki 4xx/5xx bo'lsa xat ketadi.
                return Allow("agent error: " + ex.Message);
            }
        }

        // Agentdan GET /outlook/policy -> {"blockMode": bool, "blockIfOffline": bool}.
        // AskAgent kabi sinxron HttpWebRequest (deadlock bo'lmasin).
        // Muvaffaqiyatli javob diskka keshlanadi. Agent ishlamasa, timeout yoki xato bo'lsa — null
        // (chaqiruvchi keshga qaraydi).
        private static PolicyReply FetchPolicy()
        {
            try
            {
                var http = (HttpWebRequest)WebRequest.Create(AgentPolicyUrl);
                http.Method = "GET";
                http.Headers["Authorization"] = "Bearer " + AgentToken;
                http.Timeout = PolicyTimeoutMs;
                http.ReadWriteTimeout = PolicyTimeoutMs;
                http.Proxy = null;

                using (var response = (HttpWebResponse)http.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    PolicyReply policy = JsonConvert.DeserializeObject<PolicyReply>(reader.ReadToEnd());
                    if (policy != null)
                    {
                        SavePolicyCache(policy);
                        // Agent javob berdi = aloqa bor. Navbat fonda yuboriladi — chaqiruvchi (ItemSend) kutmaydi.
                        StartFlush();
                    }
                    return policy;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Startup'dagi fon Task va ItemSend bir vaqtda yozishi/o'qishi mumkin — bitta qulf.
        private static readonly object PolicyCacheLock = new object();

        // Avval vaqtinchalik faylga yoziladi, keyin almashtiriladi: o'qiyotgan tomon yarim yozilgan faylni ko'rmaydi.
        private static void SavePolicyCache(PolicyReply policy)
        {
            try
            {
                lock (PolicyCacheLock)
                {
                    Directory.CreateDirectory(AddInDataDir);
                    string tempPath = PolicyCachePath + ".tmp";
                    File.WriteAllText(tempPath, JsonConvert.SerializeObject(policy), Encoding.UTF8);

                    if (File.Exists(PolicyCachePath)) File.Replace(tempPath, PolicyCachePath, null);
                    else File.Move(tempPath, PolicyCachePath);
                }
            }
            catch
            {
                // Kesh yozilmasa ham xat yuborish to'xtamasin.
            }
        }

        // Bloklangan xatni lokal navbatga yozadi. Agent qaytganda FlushQueue navbatni agentga yuboradi.
        // Fayl nomi vaqtdan boshlanadi — nom bo'yicha saralash = yuborilish tartibi.
        // .tmp -> .json: navbatni o'qiydigan tomon (fon flush) yarim yozilgan faylni olmaydi, u faqat *.json ni oladi.
        private static bool QueueOffline(OutlookMailPayload payload, string reason)
        {
            try
            {
                var queued = new QueuedMail
                {
                    Sender = payload.Sender,
                    Recipients = payload.Recipients,
                    Subject = payload.Subject,
                    Body = payload.Body,
                    Attachments = payload.Attachments,
                    Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Reason = reason,
                };

                Directory.CreateDirectory(OfflineQueueDir);
                string name = DateTime.Now.ToString("yyyyMMddHHmmssfff") + "_" + Guid.NewGuid().ToString("N");
                string tempPath = Path.Combine(OfflineQueueDir, name + ".tmp");
                File.WriteAllText(tempPath, JsonConvert.SerializeObject(queued), Encoding.UTF8);
                File.Move(tempPath, Path.Combine(OfflineQueueDir, name + ".json"));
                return true;
            }
            catch
            {
                return false;
            }
        }

        // 1 = navbat hozir yuborilmoqda. Timer va StartFlush bir vaqtda kelsa ham faqat bittasi ishlaydi
        // (aks holda bitta fayl ikki marta yuborilib, serverda xat ikki marta paydo bo'lardi).
        private static int _flushRunning;

        // Navbatni fonda yuborishni boshlaydi va darhol qaytadi (javob kutilmaydi).
        private static void StartFlush()
        {
            System.Threading.Tasks.Task.Run(() => FlushQueue());
        }

        private enum FlushResult { Sent, Rejected, Failed }

        // Navbatdagi *.json fayllarni eskisidan boshlab agentning /outlook/queued ga beradi.
        //   Sent     — agent qabul qildi: fayl o'chiriladi.
        //   Rejected — agent 400 qaytardi (fayl buzuq): .bad ga o'giriladi, navbat tiqilib qolmaydi.
        //   Failed   — agent yo'q / timeout / boshqa xato: to'xtaymiz, qolganlari keyingi safar (tartib buzilmaydi).
        private static void FlushQueue()
        {
            if (System.Threading.Interlocked.Exchange(ref _flushRunning, 1) == 1) return;
            try
            {
                if (!Directory.Exists(OfflineQueueDir)) return;

                string[] files = Directory.GetFiles(OfflineQueueDir, "*.json");
                // Nom vaqtdan boshlanadi — ordinal saralash = yozilish tartibi.
                Array.Sort(files, StringComparer.Ordinal);

                foreach (string file in files)
                {
                    FlushResult result = SendQueued(file);

                    if (result == FlushResult.Sent)
                    {
                        try { File.Delete(file); } catch { }
                    }
                    else if (result == FlushResult.Rejected)
                    {
                        try { File.Move(file, file + ".bad"); } catch { }
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch
            {
                // Fon oqimi — xato Outlook'ni yiqitmasin; keyingi timer aylanishida qayta urinamiz.
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _flushRunning, 0);
            }
        }

        // Bitta navbat faylini agentga beradi. Fayl tanasi o'zgarishsiz ketadi (QueuedMail JSON'i).
        private static FlushResult SendQueued(string file)
        {
            try
            {
                // ReadAllText BOM'ni olib tashlaydi, GetBytes esa qo'shmaydi — agentga toza UTF-8 boradi.
                byte[] bytes = Encoding.UTF8.GetBytes(File.ReadAllText(file, Encoding.UTF8));

                var http = (HttpWebRequest)WebRequest.Create(AgentQueuedUrl);
                http.Method = "POST";
                http.ContentType = "application/json; charset=utf-8";
                http.Headers["Authorization"] = "Bearer " + AgentToken;
                http.Timeout = QueuedTimeoutMs;
                http.ReadWriteTimeout = QueuedTimeoutMs;
                http.Proxy = null;
                http.ContentLength = bytes.Length;

                using (Stream requestStream = http.GetRequestStream())
                {
                    requestStream.Write(bytes, 0, bytes.Length);
                }

                using (var response = (HttpWebResponse)http.GetResponse())
                {
                    return FlushResult.Sent;
                }
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse r && r.StatusCode == HttpStatusCode.BadRequest)
            {
                ex.Response.Dispose();
                return FlushResult.Rejected;
            }
            catch
            {
                return FlushResult.Failed;
            }
        }

        // Oxirgi ma'lum policy. Kesh yo'q yoki buzilgan bo'lsa — null (chaqiruvchi fail-open qiladi).
        private static PolicyReply LoadPolicyCache()
        {
            try
            {
                lock (PolicyCacheLock)
                {
                    if (!File.Exists(PolicyCachePath)) return null;
                    return JsonConvert.DeserializeObject<PolicyReply>(File.ReadAllText(PolicyCachePath, Encoding.UTF8));
                }
            }
            catch
            {
                return null;
            }
        }

        private static AgentReply Allow(string reason)
        {
            return new AgentReply { Block = false, Reason = reason };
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

        private class AgentReply
        {
            [JsonProperty("block")] public bool Block { get; set; }
            [JsonProperty("reason")] public string Reason { get; set; }
            // Agent JSON'ida yo'q — add-in o'zi qo'yadi: so'rov agentga umuman yetmadi (ulanish rad etildi).
            [JsonIgnore] public bool AgentUnreachable { get; set; }
        }

        // Navbatdagi (agent yo'qligida bloklangan) xat: /outlook payload'i + asl vaqt va sabab.
        // Agent qaytganda shu fayl o'zgarishsiz agentning POST /outlook/queued ga yuboriladi (FlushQueue).
        private class QueuedMail : OutlookMailPayload
        {
            // Agentdagi DB.Now() formati: "yyyy-MM-dd HH:mm:ss" (lokal vaqt) — serverda asl yuborish vaqti ko'rinsin.
            [JsonProperty("time")] public string Time { get; set; }
            [JsonProperty("reason")] public string Reason { get; set; }
        }

        // Agentdagi InjectorListener /outlook/policy javobi. Shu shaklda policy.json ga ham yoziladi.
        private class PolicyReply
        {
            // Add-in faqat shu bayroqqa qaraydi: true bo'lsa — agent bor bo'lsa AskAgent, yo'q bo'lsa blok + navbat.
            // Agent javobida "blockIfOffline" ham bor, lekin u AGENT -> BACKEND aloqasi uchun (agentning o'z ishi),
            // add-in uni o'qimaydi.
            [JsonProperty("blockMode")] public bool BlockMode { get; set; }
        }

        // Outlook COM xususiyatlari kutilmaganda exception tashlaydi — xato bo'lsa default qaytaradi.
        private static T SafeGet<T>(Func<T> getter)
        {
            try { return getter(); }
            catch { return default(T); }
        }

        // Amaliy tekshiruv (RFC 5321 ning keng tarqalgan qismi; qo'shtirnoqli local qism va IP-domen qo'llanmaydi):
        //   - aniq bitta "@", hech qayerda bo'shliq yo'q;
        //   - local qism: 1..64 belgi, "." bilan boshlanmaydi/tugamaydi, ".." yo'q, maxsus belgilar ( ) < > [ ] : ; , \ " yo'q;
        //   - domen: 1..253 belgi, kamida 2 bo'lak; har bo'lak 1..63 belgi, faqat harf/raqam/"-",
        //     "-" bilan boshlanmaydi/tugamaydi; oxirgi bo'lak (TLD) kamida 2 belgi va faqat raqamdan iborat emas.
        private static bool IsEmail(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 254) return false;

            int at = s.IndexOf('@');
            if (at <= 0 || at != s.LastIndexOf('@')) return false;

            string localPart = s.Substring(0, at);
            string domainPart = s.Substring(at + 1);

            return IsValidLocalPart(localPart) && IsValidDomain(domainPart);
        }

        private static bool IsValidLocalPart(string local)
        {
            if (local.Length == 0 || local.Length > 64) return false;
            if (local[0] == '.' || local[local.Length - 1] == '.' || local.Contains("..")) return false;

            foreach (char c in local)
            {
                // Faqat ASCII ko'rinadigan belgilar (33..126), bo'shliq va boshqaruv belgilari yo'q.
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
                // Bo'sh bo'lak — "a@.x", "a@x." yoki "a@x..y" holatlari.
                if (label.Length == 0 || label.Length > 63) return false;
                if (label[0] == '-' || label[label.Length - 1] == '-') return false;

                foreach (char c in label)
                {
                    bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-';
                    if (!ok) return false;
                }
            }

            // TLD: "a@x.c" yoki "a@1.2" — email emas. Punycode TLD ("xn--p1ai") raqam/"-" o'z ichiga olishi mumkin.
            string tld = labels[labels.Length - 1];
            if (tld.Length < 2) return false;

            bool allDigits = true;
            foreach (char c in tld) if (c < '0' || c > '9') { allDigits = false; break; }
            return !allDigits;
        }

        // Outlook.com'ning ichki manzili (outlook_<hex>@outlook.com) — foydalanuvchining haqiqiy emaili emas.
        private static bool IsInternalOutlookAddress(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;

            return s.StartsWith("outlook_", StringComparison.OrdinalIgnoreCase)
                && s.EndsWith("@outlook.com", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsRealEmail(string s)
        {
            return IsEmail(s) && !IsInternalOutlookAddress(s);
        }

        private void ThisAddIn_Shutdown(object sender, System.EventArgs e)
        {
            // Note: Outlook no longer raises this event. If you have code that
            //    must run when Outlook shuts down, see https://go.microsoft.com/fwlink/?LinkId=506785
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
