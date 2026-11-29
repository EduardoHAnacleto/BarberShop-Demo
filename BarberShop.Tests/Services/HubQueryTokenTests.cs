using System.Text.RegularExpressions;
using FluentAssertions;

namespace BarberShop.Tests.Services;

/// <summary>
/// Guards the SignalR query-string token configuration in SwaggerExtensions.
///
/// The JS client cannot put a JWT in a header on the WebSocket or SSE
/// transports, so it appends ?access_token=. Negotiate is an XHR and does
/// send the header, so when the server ignores the query parameter the two
/// halves of one connection disagree and the transport upgrade 403s.
///
/// Nothing surfaced that as an error: the client fell back to long polling,
/// eight hubs each held a poll open, and browsers cap HTTP/1.1 at six
/// connections per origin — so unrelated API calls queued forever and admin
/// pages hung mid-save. Worth a test precisely because the failure mode is
/// silent.
///
/// These read the two source files rather than spinning up a host: the defect
/// was a list drifting out of step with the route table, which is exactly what
/// comparing the two catches.
/// </summary>
public class HubQueryTokenTests
{
    private static string RepoFile(params string[] parts)
    {
        // Walk up to the repository root. There is no .sln here, so the
        // anchor is the API project file itself.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "BarberShop.API", "BarberShop.API.csproj")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the tests must run inside the repository");
        return Path.Combine(dir!.FullName, Path.Combine(parts));
    }

    private static List<string> MappedHubPaths()
    {
        var program = File.ReadAllText(RepoFile("BarberShop.API", "Program.cs"));
        return Regex.Matches(program, @"MapHub<\w+>\(""(?<path>/\w+)""\)")
            .Select(m => m.Groups["path"].Value)
            .ToList();
    }

    private static List<string> AllowedHubPaths()
    {
        var ext = File.ReadAllText(RepoFile("BarberShop.API", "Extensions", "SwaggerExtensions.cs"));
        var block = Regex.Match(ext, @"HubPaths\s*=\s*\[(?<body>.*?)\]", RegexOptions.Singleline);
        block.Success.Should().BeTrue("SwaggerExtensions must declare a HubPaths list");

        return Regex.Matches(block.Groups["body"].Value, @"""(?<path>/\w+)""")
            .Select(m => m.Groups["path"].Value)
            .ToList();
    }

    [Fact]
    public void EveryMappedHub_AcceptsTheQueryStringToken()
    {
        var mapped = MappedHubPaths();
        mapped.Should().NotBeEmpty("Program.cs maps the SignalR hubs");

        // A hub mapped but missing here authenticates on negotiate and then
        // 403s its own WebSocket upgrade.
        AllowedHubPaths().Should().BeEquivalentTo(mapped);
    }

    [Fact]
    public void TheQueryStringToken_IsNotAcceptedOutsideHubs()
    {
        var ext = File.ReadAllText(RepoFile("BarberShop.API", "Extensions", "SwaggerExtensions.cs"));

        // A token in a query string leaks into proxy logs, browser history and
        // Referer headers, so it is read only where the transport leaves no
        // alternative. If the path guard is ever dropped, every endpoint would
        // start accepting credentials in the URL.
        ext.Should().Contain("IsHubPath(context.HttpContext.Request.Path)");

        AllowedHubPaths().Should().OnlyContain(
            p => p.EndsWith("Hub", StringComparison.Ordinal),
            "only hub routes may take the token from the query string");
    }
}
