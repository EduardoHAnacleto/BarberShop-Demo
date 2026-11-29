using FluentAssertions;
using System.Text.RegularExpressions;

namespace BarberShop.Tests.Extensions;

/// <summary>
/// ForwardedHeadersSetup trusts X-Forwarded-For from every peer in the
/// private ranges, which is only safe while nothing but the proxy and this
/// machine can reach the API. A compose file that publishes the API port on
/// every interface undoes that: a machine on the LAN connects from a private
/// address, forges the header, and gets a fresh auth rate-limit bucket per
/// request. These read the compose files, like SchemaScriptTests, because the
/// guard is a line in them.
///
/// The same holds for every other port the stacks publish, and with less in
/// the way: SQL Server (sa, and in the standalone file a password written in
/// the file), Redis with no password, and Prometheus, Loki, Tempo and a
/// Grafana that signs everyone in as Admin, none of which asks for a login.
/// </summary>
public class ApiPortExposureTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "BarberShop.API", "BarberShop.API.csproj")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the tests must run inside the repository");
        return Path.Combine(dir!.FullName, Path.Combine(parts));
    }

    [Theory]
    [InlineData("docker-compose.yml")]
    [InlineData("docker-compose.standalone.yml")]
    public void TheApiPort_IsPublishedOnLoopbackOnly(string composeFile)
    {
        var compose = File.ReadAllText(RepoFile(composeFile)).Replace("\r\n", "\n");

        var api = Regex.Match(compose, @"(?ms)^  api:\n(.*?)(?=^  \S)");
        api.Success.Should().BeTrue($"{composeFile} defines the api service");

        var published = Regex.Matches(api.Groups[1].Value, @"(?m)^\s+- ""(?<mapping>[^""]*:8080)""\s*$")
            .Select(m => m.Groups["mapping"].Value)
            .ToList();

        published.Should().Equal("127.0.0.1:8080:8080");
    }

    // Every "host:container" entry under a service's ports:, by service.
    private static Dictionary<string, List<string>> PublishedPorts(string composeFile)
    {
        var compose = File.ReadAllText(RepoFile(composeFile)).Replace("\r\n", "\n");

        // Only the services: section; the volumes: and configs: sections
        // below it are indented the same way.
        var services = Regex.Match(compose, @"(?ms)^services:\n(.*?)(?=^\S|\z)").Groups[1].Value;

        return Regex.Matches(services, @"(?ms)^  (?<name>[\w-]+):\n(?<body>.*?)(?=^  \S|\z)")
            .Select(service => (
                Name: service.Groups["name"].Value,
                Ports: Regex.Match(service.Groups["body"].Value, @"(?m)^    ports:\n((?:^      - .*\n?)+)")))
            .Where(s => s.Ports.Success)
            .ToDictionary(
                s => s.Name,
                s => Regex.Matches(s.Ports.Groups[1].Value, @"(?m)^      - ""?(?<mapping>[^""\s]+)""?\s*$")
                    .Select(m => m.Groups["mapping"].Value)
                    .ToList());
    }

    [Theory]
    [InlineData("docker-compose.yml")]
    [InlineData("docker-compose.standalone.yml")]
    public void EveryPublishedPort_IsOnLoopbackOnly(string composeFile)
    {
        var published = PublishedPorts(composeFile);

        // So that a file the parser cannot read fails here instead of
        // passing with nothing checked.
        published.Keys.Should().BeEquivalentTo(
            ["sqlserver", "redis", "api", "prometheus", "loki", "tempo", "grafana"]);

        // Every exposed service named at once, not just the first.
        using var scope = new FluentAssertions.Execution.AssertionScope();
        foreach (var (service, mappings) in published)
            mappings.Should().NotBeEmpty().And.OnlyContain(
                mapping => mapping.StartsWith("127.0.0.1:"),
                $"{service} in {composeFile} must not be reachable from the LAN");
    }
}
