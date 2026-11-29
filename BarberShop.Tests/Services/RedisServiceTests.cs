using BarberShop.Infrastructure.Services;
using FluentAssertions;
using Moq;
using StackExchange.Redis;
using System.Net;

namespace BarberShop.Tests.Services;

public class RedisServiceTests
{
    // =========================
    // SETUP
    // =========================
    private readonly Mock<IDatabase> _db = new();
    private readonly Mock<IServer> _server = new();
    private readonly RedisService _sut;

    // Every command the service sent, in order.
    private readonly List<string> _commands = [];

    public RedisServiceTests()
    {
        var endpoint = new DnsEndPoint("redis", 6379);

        var multiplexer = new Mock<IConnectionMultiplexer>();
        multiplexer.Setup(m => m.GetDatabase(It.IsAny<int>(), It.IsAny<object>()))
            .Returns(_db.Object);
        multiplexer.Setup(m => m.GetEndPoints(It.IsAny<bool>()))
            .Returns(new EndPoint[] { endpoint });
        multiplexer.Setup(m => m.GetServer(endpoint, It.IsAny<object>()))
            .Returns(_server.Object);

        _sut = new RedisService(multiplexer.Object);
    }

    // =========================
    // INVALIDATE BY PREFIX
    // =========================

    // The INCR is what invalidates (BaseService reads under the new version
    // from then on); the sweep only frees memory. It comes first: swept
    // first, a reader that loaded before the write could store its old list
    // again between the sweep and the INCR, and serve it to readers there.
    [Fact]
    public async Task InvalidateByPrefix_BumpsThePrefixVersionBeforeDeletingAnyKey()
    {
        // Arrange
        _db.Setup(d => d.StringIncrementAsync(It.IsAny<RedisKey>(), It.IsAny<long>(), It.IsAny<CommandFlags>()))
            .Callback((RedisKey key, long by, CommandFlags _) => _commands.Add($"INCRBY {key} {by}"))
            .ReturnsAsync(1L);
        _server.Setup(s => s.Keys(
                It.IsAny<int>(), It.IsAny<RedisValue>(), It.IsAny<int>(),
                It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CommandFlags>()))
            .Callback((int _, RedisValue pattern, int _, long _, int _, CommandFlags _) =>
                _commands.Add($"SCAN {pattern}"))
            .Returns(new RedisKey[] { "appointments:v0:all", "appointments:v0:7" });
        _db.Setup(d => d.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .Callback((RedisKey key, CommandFlags _) => _commands.Add($"DEL {key}"))
            .ReturnsAsync(true);

        // Act
        await _sut.InvalidateByPrefixAsync("appointments");

        // Assert
        _commands.Should().Equal(
            "INCRBY cachever:appointments 1",
            "SCAN appointments*",
            "DEL appointments:v0:all",
            "DEL appointments:v0:7");
    }

    // =========================
    // PREFIX VERSION
    // =========================
    [Fact]
    public async Task GetPrefixVersion_IsZeroBeforeTheFirstInvalidation_ThenTheCounter()
    {
        // Arrange
        _db.Setup(d => d.StringGetAsync((RedisKey)"cachever:appointments", It.IsAny<CommandFlags>()))
            .ReturnsAsync(RedisValue.Null);
        _db.Setup(d => d.StringGetAsync((RedisKey)"cachever:customers", It.IsAny<CommandFlags>()))
            .ReturnsAsync((RedisValue)3);

        // Act & Assert
        (await _sut.GetPrefixVersionAsync("appointments")).Should().Be(0);
        (await _sut.GetPrefixVersionAsync("customers")).Should().Be(3);
    }
}
