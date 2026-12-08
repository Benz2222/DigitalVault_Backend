using DigitalVault.API.Extensions;
using DigitalVault.BLL.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit;

public sealed class OptionsTrimmingTests
{
    private static ServiceProvider Build(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(
            new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = "Development" });
        services.AddAuthOptions();
        return services.BuildServiceProvider();
    }

    [Fact]
    public void VnPayOptions_AreTrimmedWhenBound()
    {
        using var sp = Build(new()
        {
            ["VnPay:TmnCode"] = "RSFUCBYA\n",
            ["VnPay:HashSecret"] = "  secret\r\n",
            ["VnPay:BaseUrl"] = "\thttps://sandbox.vnpayment.vn/paymentv2/vpcpay.html \n",
            ["VnPay:ReturnUrl"] = "https://app.example/return\r\n",
            ["VnPay:Version"] = "2.1.0 ",
        });

        var o = sp.GetRequiredService<IOptions<VnPayOptions>>().Value;

        Assert.Equal("RSFUCBYA", o.TmnCode);
        Assert.Equal("secret", o.HashSecret);
        Assert.Equal("https://sandbox.vnpayment.vn/paymentv2/vpcpay.html", o.BaseUrl);
        Assert.Equal("https://app.example/return", o.ReturnUrl);
        Assert.Equal("2.1.0", o.Version);
        Assert.True(o.IsConfigured);
    }

    [Fact]
    public void VnPayOptions_WhitespaceOnlyValues_StayNotConfigured()
    {
        using var sp = Build(new()
        {
            ["VnPay:TmnCode"] = " \r\n",
            ["VnPay:HashSecret"] = "\t",
        });

        var o = sp.GetRequiredService<IOptions<VnPayOptions>>().Value;

        Assert.Equal(string.Empty, o.TmnCode);
        Assert.Equal(string.Empty, o.HashSecret);
        Assert.False(o.IsConfigured);
    }

    [Fact]
    public void SmtpOptions_AreTrimmedWhenBound()
    {
        using var sp = Build(new()
        {
            ["Smtp:Host"] = " in-v3.mailjet.com \r\n",
            ["Smtp:UserName"] = "user\n",
            ["Smtp:Password"] = "pass\r\n",
            ["Smtp:FromAddress"] = "no-reply@example.com\n",
            ["Smtp:FromName"] = " DigitalVault \n",
            ["Smtp:Port"] = "587",
        });

        var o = sp.GetRequiredService<IOptions<SmtpOptions>>().Value;

        Assert.Equal("in-v3.mailjet.com", o.Host);
        Assert.Equal("user", o.UserName);
        Assert.Equal("pass", o.Password);
        Assert.Equal("no-reply@example.com", o.FromAddress);
        Assert.Equal("DigitalVault", o.FromName);
        Assert.Equal(587, o.Port);
        Assert.True(o.IsConfigured);
    }

    [Fact]
    public void SmtpOptions_WhitespaceOnlyHost_IsNotConfigured()
    {
        using var sp = Build(new() { ["Smtp:Host"] = "\n", ["Smtp:FromAddress"] = " " });

        var o = sp.GetRequiredService<IOptions<SmtpOptions>>().Value;

        Assert.False(o.IsConfigured);
    }
}
