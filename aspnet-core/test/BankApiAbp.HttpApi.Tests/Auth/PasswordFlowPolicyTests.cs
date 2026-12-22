using BankApiAbp;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Xunit;

namespace BankApiAbp.HttpApi.Tests.Auth;

// Password grant (kullanıcı adı/şifre ile doğrudan token) yalnızca yerel ortamlarda açık olmalı.
public class PasswordFlowPolicyTests
{
    [Theory]
    [InlineData("Development", true)]
    [InlineData("Test", true)]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    public void Default_Depends_On_Environment(string environment, bool expected)
    {
        BankApiAbpHttpApiHostModule.IsPasswordFlowAllowed(new FakeEnv(environment), Config())
            .Should().Be(expected);
    }

    [Fact]
    public void Can_Be_Disabled_Explicitly_In_Development()
    {
        BankApiAbpHttpApiHostModule.IsPasswordFlowAllowed(new FakeEnv("Development"), Config("false"))
            .Should().BeFalse();
    }

    [Fact]
    public void Can_Be_Enabled_Explicitly_In_Production()
    {
        BankApiAbpHttpApiHostModule.IsPasswordFlowAllowed(new FakeEnv("Production"), Config("true"))
            .Should().BeTrue();
    }

    private static IConfiguration Config(string? allowPasswordFlow = null)
    {
        var values = new Dictionary<string, string?>();
        if (allowPasswordFlow != null)
            values["AuthServer:AllowPasswordFlow"] = allowPasswordFlow;

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private sealed class FakeEnv : IWebHostEnvironment
    {
        public FakeEnv(string name) => EnvironmentName = name;

        public string EnvironmentName { get; set; }
        public string ApplicationName { get; set; } = "BankApiAbp";
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
