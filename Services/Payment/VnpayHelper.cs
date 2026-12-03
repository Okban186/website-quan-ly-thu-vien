using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WebsiteQuanLyThuVien.Models.Payment;

namespace WebsiteQuanLyThuVien.Services.Payment;

public static partial class VnpayHelper
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public static string BuildPaymentUrl(
        VnpayOptions options,
        string txnRef,
        decimal amountVnd,
        string orderInfo,
        string clientIp,
        string returnUrl,
        DateTime createdUtc,
        DateTime expiresUtc)
    {
        var createGmt7 = new DateTimeOffset(DateTime.SpecifyKind(createdUtc, DateTimeKind.Utc)).ToOffset(VietnamOffset);
        var expireGmt7 = new DateTimeOffset(DateTime.SpecifyKind(expiresUtc, DateTimeKind.Utc)).ToOffset(VietnamOffset);

        var data = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["vnp_Version"] = options.Version,
            ["vnp_Command"] = options.Command,
            ["vnp_TmnCode"] = options.TmnCode.Trim(),
            ["vnp_Amount"] = ((long)Math.Round(amountVnd * 100m, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture),
            ["vnp_CreateDate"] = createGmt7.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
            ["vnp_CurrCode"] = options.CurrCode,
            ["vnp_IpAddr"] = NormalizeIp(clientIp),
            ["vnp_Locale"] = options.Locale,
            ["vnp_OrderInfo"] = SanitizeOrderInfo(orderInfo),
            ["vnp_OrderType"] = "other",
            ["vnp_ReturnUrl"] = returnUrl,
            ["vnp_ExpireDate"] = expireGmt7.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
            ["vnp_TxnRef"] = txnRef
        };

        var queryBuilder = new StringBuilder();
        foreach (var (key, value) in data)
        {
            if (string.IsNullOrEmpty(value)) continue;
            queryBuilder.Append(WebUtility.UrlEncode(key));
            queryBuilder.Append('=');
            queryBuilder.Append(WebUtility.UrlEncode(value));
            queryBuilder.Append('&');
        }

        var rawSignData = queryBuilder.ToString().TrimEnd('&');
        var secureHash = ComputeHmacSha512(options.HashSecret.Trim(), rawSignData);

        return $"{options.BaseUrl}?{rawSignData}&vnp_SecureHash={secureHash}";
    }

    public static bool ValidateSignature(IQueryCollection query, string hashSecret)
    {
        var receivedHash = query["vnp_SecureHash"].ToString();
        if (string.IsNullOrWhiteSpace(receivedHash) || string.IsNullOrWhiteSpace(hashSecret))
            return false;

        var data = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query)
        {
            if (!pair.Key.StartsWith("vnp_", StringComparison.Ordinal)) continue;
            if (pair.Key is "vnp_SecureHash" or "vnp_SecureHashType") continue;

            var value = pair.Value.ToString();
            if (!string.IsNullOrEmpty(value))
                data[pair.Key] = value;
        }

        var signBuilder = new StringBuilder();
        foreach (var (key, value) in data)
        {
            signBuilder.Append(WebUtility.UrlEncode(key));
            signBuilder.Append('=');
            signBuilder.Append(WebUtility.UrlEncode(value));
            signBuilder.Append('&');
        }

        var signData = signBuilder.ToString().TrimEnd('&');
        var expectedHash = ComputeHmacSha512(hashSecret.Trim(), signData);

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expectedHash.ToLowerInvariant()),
            Encoding.UTF8.GetBytes(receivedHash.Trim().ToLowerInvariant()));
    }

    private static string ComputeHmacSha512(string key, string inputData)
    {
        using var hmac = new HMACSHA512(Encoding.UTF8.GetBytes(key));
        var hashBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(inputData));
        return Convert.ToHexStringLower(hashBytes);
    }

    private static string SanitizeOrderInfo(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(c switch { 'đ' => 'd', 'Đ' => 'D', _ => c });
        }

        var ascii = InvalidCharsRegex().Replace(sb.ToString().Normalize(NormalizationForm.FormC), " ");
        ascii = MultiSpaceRegex().Replace(ascii, " ").Trim();
        return ascii.Length > 200 ? ascii[..200] : ascii;
    }

    private static string NormalizeIp(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip) || ip == "::1") return "127.0.0.1";
        var first = ip.Split(',')[0].Trim();
        return first.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) ? first[7..] : first;
    }

    [GeneratedRegex(@"[^a-zA-Z0-9 \-_./:]")]
    private static partial Regex InvalidCharsRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();
}