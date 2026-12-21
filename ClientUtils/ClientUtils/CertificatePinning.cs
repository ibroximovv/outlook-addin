using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CommonUtils;
using CommonUtils.Db;

namespace ClientUtils;

/// <summary>
/// Real: ClientUtils/CertificatePinning.cs. Server sertifikati self-signed va unda IP yo'q — CA zanjiri va nom
/// tekshirilMAYDI. Faqat kalit: SHA-256(SubjectPublicKeyInfo) AgentInfo.ServerSpkiSha256 da bo'lishi shart
/// (sertifikat yangilansa ham kalit o'sha bo'lsa pin o'zgarmaydi).
/// </summary>
public static class CertificatePinning
{
    public static HttpClientHandler CreateHandler() => new() { ServerCertificateCustomValidationCallback = (_, cert, _, _) => Validate(cert) };

    // Socket.IO (ClientWebSocket.Options.RemoteCertificateValidationCallback) uchun — imzosi HttpClient'nikidan boshqa,
    // tekshiruv esa bir xil: 3503 da ham 3501 dagi sertifikat turadi.
    public static bool ValidateSocket(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors errors)
    {
        if (certificate == null) return false;
        // PublicKey faqat X509Certificate2 da bor — nusxa olib tekshiramiz.
        using var cert = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return Validate(cert);
    }

    private static bool Validate(X509Certificate2 cert)
    {
        if (cert == null) return false;

        // = openssl x509 -pubkey | openssl pkey -pubin -outform DER | openssl dgst -sha256 -binary | base64
        var pin = Convert.ToBase64String(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));
        if (AgentInfo.ServerSpkiSha256.Contains(pin)) return true;

        // Sertifikat almashgan bo'lsa yangi pin shu qatorda ko'rinadi.
        DB.WriteError("CertificatePinning", $"Server sertifikati pin'ga mos emas: {cert.Subject}, pin={pin}");
        return false;
    }
}
