using System.Reflection;
using FlowiseTrace.Core;

namespace FlowiseTrace.Tests;

/// <summary>About dialog data: central version, fixed texts and the only links handed to the browser.</summary>
public sealed class AppInfoTests
{
    [Fact]
    public void Version_ComesFromTheCentralAssemblyVersion()
    {
        var assembly = typeof(AppInfo).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        Assert.Equal("0.1.0", AppInfo.Version);
        Assert.Equal(informational, AppInfo.Version);
    }

    [Fact]
    public void AssemblyMetadata_NamesProductAndAuthor()
    {
        var assembly = typeof(AppInfo).Assembly;
        Assert.Equal(AppInfo.ProductName, assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product);
        Assert.Equal(AppInfo.Author, assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company);
        Assert.Equal("Copyright (c) 2026 Anatolii Timofieiev", assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright);
    }

    [Fact]
    public void Texts_MatchTheReleaseWording()
    {
        Assert.Equal("Flowise Trace", AppInfo.ProductName);
        Assert.Equal("Copy. Export. Investigate.", AppInfo.Tagline);
        Assert.Equal("Anatolii Timofieiev", AppInfo.Author);
        Assert.Equal("© 2026 Anatolii Timofieiev", AppInfo.Copyright);
    }

    [Theory]
    [InlineData(AppInfo.RepositoryUrl, "github.com", "/akatimofey/flowise-trace")]
    [InlineData(AppInfo.AuthorProfileUrl, "www.linkedin.com", "/in/atimofieiev/")]
    public void Links_AreFixedPublicHttpsAddresses(string url, string host, string path)
    {
        var uri = new Uri(url, UriKind.Absolute);
        Assert.Equal(Uri.UriSchemeHttps, uri.Scheme);
        Assert.Equal(host, uri.Host);
        Assert.Equal(path, uri.AbsolutePath);
        Assert.True(string.IsNullOrEmpty(uri.Query));
        Assert.True(string.IsNullOrEmpty(uri.UserInfo));
        Assert.True(AppInfo.IsExternalLink(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://github.com/akatimofey/flowise-trace")]
    [InlineData("https://github.com/akatimofey/flowise-trace/releases")]
    [InlineData("https://github.com/akatimofey/flowise-trace?x=1")]
    [InlineData("https://GITHUB.com/akatimofey/flowise-trace")]
    [InlineData("https://www.linkedin.com/in/atimofieiev")]
    [InlineData("https://flowise.example.com/")]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("C:\\Windows\\System32\\cmd.exe")]
    public void IsExternalLink_RejectsEverythingElse(string? url) => Assert.False(AppInfo.IsExternalLink(url));
}
