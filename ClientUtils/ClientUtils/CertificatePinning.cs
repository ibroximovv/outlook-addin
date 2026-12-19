using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CommonUtils;
using CommonUtils.Db;

namespace ClientUtils;

/// <summary>
/// Real: ClientUtils/CertificatePinning.cs — server sertifikatini SPKI pinning bilan tekshirish.
///
/// Nima uchun kerak: server sertifikati self-signed (CN=Datagaze, o'zi-o'zini imzolagan). Windows uni tanimaydi
/// va oddiy HttpClient ulanishni rad etadi. Sertifikatni Windows'ga "ishonchli" qilib qo'shish o'rniga agent
/// serverning public key'ini oldindan biladi va faqat shu kalitga ega serverga ulanadi.
///
/// SPKI = SubjectPublicKeyInfo — sertifikat ichidagi public key (algoritm + kalit baytlari, DER).
/// Pin = SHA-256(SPKI), base64. Sertifikat qayta chiqarilsa ham (yangi muddat), kalit o'sha bo'lsa pin o'zgarmaydi.
///
/// Diqqat: CA zanjiri va nom (CN/SAN) tekshirilMAYDI — real sertifikatda IP yo'q (SAN yo'q), nom tekshiruvi doim
/// xato berardi. Xavfsizlikni faqat pin ta'minlaydi: hujumchi o'z sertifikatini qo'ysa, uning kaliti boshqa bo'ladi.
/// </summary>
public static class CertificatePinning
{
    // Sertifikat pin ro'yxatida bormi. Imzo RemoteCertificateValidationCallback bilan bir xil.
    public static bool Validate(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors errors)
    {
        if (certificate == null) return false;

        // X509Certificate -> X509Certificate2 (PublicKey xossasi faqat 2-versiyada bor).
        using var cert = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());

        // ExportSubjectPublicKeyInfo — SPKI ni DER baytlarda beradi; SHA-256 -> base64 = pin.
        // (openssl'da xuddi shu: openssl x509 -pubkey | openssl pkey -pubin -outform DER | openssl dgst -sha256 -binary | base64)
        var pin = Convert.ToBase64String(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));

        if (AgentInfo.ServerSpkiSha256.Contains(pin)) return true;

        // Ulanish rad etiladi. Pin'ni logga yozamiz — server sertifikati almashtirilgan bo'lsa, yangi pin shu yerda ko'rinadi.
        DB.WriteError("CertificatePinning", $"Server sertifikati pin'ga mos emas: {cert.Subject}, pin={pin}");
        return false;
    }

    // HttpClient uchun handler: standart tekshiruv (Windows ishonchli CA'lari) o'rniga Validate ishlaydi.
    public static HttpClientHandler CreateHandler() => new()
    {
        ServerCertificateCustomValidationCallback = (request, cert, chain, errors) => Validate(request, cert, chain, errors)
    };
}
