using System.Security.Cryptography;
using System.Text;
using System.Web;
using DigitalVault.BLL.Integrations.VnPay;

namespace DigitalVault.Tests.Unit;

public sealed class VnPaySignerTests
{
    private const string Secret = "unit-test-hash-secret";

    private static Dictionary<string, string> Sample() => new(StringComparer.Ordinal)
    {
        ["vnp_Version"] = "2.1.0",
        ["vnp_Command"] = "pay",
        ["vnp_TmnCode"] = "TESTTMN1",
        ["vnp_Amount"] = "9900000",
        ["vnp_CurrCode"] = "VND",
        ["vnp_TxnRef"] = "DV20261203190000ABCDEF123456",
        ["vnp_OrderInfo"] = "Thanh toan goi Premium 30 ngay",
        ["vnp_ReturnUrl"] = "http://localhost:5173/payment/result",
    };

    private static Dictionary<string, string> Parse(string query)
    {
        var parsed = HttpUtility.ParseQueryString(query);
        return parsed.AllKeys.ToDictionary(k => k!, k => parsed[k]!, StringComparer.Ordinal);
    }

    [Fact]
    public void Given_Parameters_When_BuildSignData_Then_SortedOrdinalAndEncodedAndEmptyValuesSkipped()
    {
        var parameters = new Dictionary<string, string>
        {
            ["vnp_b"] = "x y",
            ["vnp_a"] = "http://a/b",
            ["vnp_empty"] = "",
            ["other"] = "ignored",
            ["vnp_SecureHash"] = "ignored",
            ["vnp_SecureHashType"] = "ignored",
        };

        Assert.Equal("vnp_a=http%3A%2F%2Fa%2Fb&vnp_b=x+y", VnPaySigner.BuildSignData(parameters));
    }

    [Fact]
    public void Given_KnownData_When_BuildQuery_Then_HashIsHmacSha512HexOfSignData()
    {
        var parameters = Sample();
        var query = VnPaySigner.BuildQuery(parameters, Secret);

        var signData = VnPaySigner.BuildSignData(parameters);
        var expected = Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(signData)));
        Assert.Equal($"{signData}&vnp_SecureHash={expected}", query);
        Assert.Equal(128, expected.Length);
    }

    [Fact]
    public void Given_SignedQuery_When_Verify_Then_RoundTripPassesAndIsCaseInsensitive()
    {
        var signed = Parse(VnPaySigner.BuildQuery(Sample(), Secret));
        Assert.True(VnPaySigner.Verify(signed, Secret));

        signed["vnp_SecureHash"] = signed["vnp_SecureHash"].ToUpperInvariant();
        signed["vnp_SecureHashType"] = "HmacSHA512"; // never part of the signed data
        Assert.True(VnPaySigner.Verify(signed, Secret));
    }

    [Fact]
    public void Given_TamperedOrForeignData_When_Verify_Then_Fails()
    {
        var signed = Parse(VnPaySigner.BuildQuery(Sample(), Secret));

        var tamperedAmount = new Dictionary<string, string>(signed) { ["vnp_Amount"] = "100" };
        Assert.False(VnPaySigner.Verify(tamperedAmount, Secret));

        var extra = new Dictionary<string, string>(signed) { ["vnp_Extra"] = "1" };
        Assert.False(VnPaySigner.Verify(extra, Secret));

        Assert.False(VnPaySigner.Verify(signed, "another-secret"));
        Assert.False(VnPaySigner.Verify(signed, string.Empty));

        var noHash = new Dictionary<string, string>(signed);
        noHash.Remove("vnp_SecureHash");
        Assert.False(VnPaySigner.Verify(noHash, Secret));

        var emptyHash = new Dictionary<string, string>(signed) { ["vnp_SecureHash"] = " " };
        Assert.False(VnPaySigner.Verify(emptyHash, Secret));
    }

    [Theory]
    [InlineData("99000", "9900000")]
    [InlineData("0", "0")]
    [InlineData("1500.50", "150050")]
    public void Given_VndAmount_When_FormatAmount_Then_TimesOneHundredAsInteger(string vnd, string expected)
        => Assert.Equal(expected, VnPaySigner.FormatAmount(decimal.Parse(vnd, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("9900000", 9900000L)]
    [InlineData("0", 0L)]
    [InlineData("-5", null)]
    [InlineData("12.5", null)]
    [InlineData("abc", null)]
    [InlineData(null, null)]
    public void Given_RawAmount_When_ParseAmount_Then_NullUnlessNonNegativeInteger(string? raw, long? expected)
        => Assert.Equal(expected, VnPaySigner.ParseAmount(raw));

    [Fact]
    public void Given_UtcInstant_When_FormatVietnamTime_Then_PlusSevenHoursCrossingMidnight()
    {
        var utc = new DateTime(2026, 12, 3, 17, 30, 5, DateTimeKind.Utc);
        Assert.Equal("20261204003005", VnPaySigner.FormatVietnamTime(utc));
        Assert.Equal("20261203190005", VnPaySigner.FormatVietnamTime(new DateTime(2026, 12, 3, 12, 0, 5, DateTimeKind.Utc)));
    }
}
