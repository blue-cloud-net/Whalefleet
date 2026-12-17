using System.Text.Json;
using System.Text.Json.Serialization;

using FluentAssertions;

using Whalefleet.Agent.Transport;

using Xunit;

namespace Whalefleet.UnitTests.Metrics;

/// <summary>
/// 宿主机采样<b>传输契约</b>的兼容性测试（0.19 阶段二）。
/// </summary>
/// <remarks>
/// <para>守护的是<b>「加字段把线上协议打断」</b>这件事：
/// <c>HostMetricsSample</c> 经 SignalR 的 JSON 协议传输，属性名直接决定线上协议。</para>
/// <para>混合版本是常态：平台升级时，存量 Agent 还在发旧格式；
/// Agent 升级时，旧平台还在按旧格式解析。两种情况都<b>不能抛异常</b>——
/// 一次反序列化异常会让直连连接被拆掉，<b>所有存量 Agent 一起下线</b>。</para>
/// </remarks>
public sealed class HostMetricsContractCompatibilityTests
{
    /// <summary>
    /// SignalR 的 JSON 协议默认用 camelCase 命名策略。
    /// </summary>
    private static readonly JsonSerializerOptions _camelCase = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// 0.19 阶段二之前的采样 JSON（只有 CPU / 负载 / 内存）。
    /// </summary>
    private const string _legacyJson = """
        {
          "cpu": [ { "cpu": "0", "mode": "user", "seconds": 12.5, "guest": false } ],
          "load1": 0.5,
          "load5": 0.4,
          "load15": 0.3,
          "bootTimeSeconds": 1700000000,
          "timeSeconds": 1700000123.5,
          "memory": [ { "key": "MemTotal_bytes", "value": 1024 } ]
        }
        """;

    /// <summary>
    /// 0.19 阶段二之后的采样 JSON（多了磁盘、网络、逐项状态与来源）。
    /// </summary>
    private const string _currentJson = """
        {
          "cpu": [ { "cpu": "0", "mode": "user", "seconds": 12.5, "guest": false } ],
          "load1": 0.5,
          "load5": 0.4,
          "load15": 0.3,
          "bootTimeSeconds": 1700000000,
          "timeSeconds": 1700000123.5,
          "memory": [ { "key": "MemTotal_bytes", "value": 1024 } ],
          "disk": { "path": "/run/host-metrics/disk-probe", "totalBytes": 1000, "usedBytes": 400, "availableBytes": 600, "usedPercent": 40 },
          "network": [ { "name": "eno2", "rxBytes": 1234, "txBytes": 5678 } ],
          "items": [ { "item": "disk", "state": "ok", "reason": null } ],
          "source": "agent-direct"
        }
        """;

    [Fact]
    public void 旧Agent的采样应当反序列化为缺能力而不是异常()
    {
        // 旧 Agent 不带磁盘 / 网络 / 逐项状态 ⇒ 反序列化得到 null。
        // 平台据此按「旧 Agent 缺能力」处理，而不是把它当成 0 或直接崩掉。
        HostMetricsSample? sample = JsonSerializer.Deserialize<HostMetricsSample>(_legacyJson, _camelCase);

        sample.Should().NotBeNull();
        sample!.Cpu.Should().ContainSingle();
        sample.Load1.Should().Be(0.5);
        sample.Disk.Should().BeNull();
        sample.Network.Should().BeNull();
        sample.Items.Should().BeNull();
        sample.Source.Should().BeNull();
    }

    [Fact]
    public void 新Agent的采样应当被旧平台忽略未知成员()
    {
        // 旧平台按旧结构解析新 JSON：多出来的成员被忽略，不抛异常。
        var legacyShape = JsonSerializer.Deserialize<LegacySample>(_currentJson, _camelCase);

        legacyShape.Should().NotBeNull();
        legacyShape!.Cpu.Should().ContainSingle();
        legacyShape.TimeSeconds.Should().Be(1700000123.5);
    }

    [Fact]
    public void 采样应当能往返序列化()
    {
        HostMetricsSample? sample = JsonSerializer.Deserialize<HostMetricsSample>(_currentJson, _camelCase);

        string json = JsonSerializer.Serialize(sample, _camelCase);

        json.Should().Contain("\"disk\"").And.Contain("\"network\"").And.Contain("\"items\"");
        json.Should().Contain("\"source\"");

        HostMetricsSample? roundTrip = JsonSerializer.Deserialize<HostMetricsSample>(json, _camelCase);

        roundTrip!.Disk!.Path.Should().Be("/run/host-metrics/disk-probe");
        roundTrip.Network.Should().ContainSingle();
        roundTrip.Items.Should().ContainSingle();
    }

    [Fact]
    public void 新成员必须追加在末尾且可选()
    {
        // 位置参数一旦被插到中间，旧数据的含义就会变。
        // 这条用例把「新增成员只能追加在末尾、且必须有默认值」钉死。
        var parameters = typeof(HostMetricsSample).GetConstructors().Single().GetParameters();

        parameters[^4].Name.Should().Be("Disk");
        parameters[^3].Name.Should().Be("Network");
        parameters[^2].Name.Should().Be("Items");
        parameters[^1].Name.Should().Be("Source");

        foreach (var parameter in parameters[^4..])
        {
            parameter.HasDefaultValue.Should().BeTrue($"新增成员 {parameter.Name} 必须是可选的");
            parameter.IsOptional.Should().BeTrue();
        }
    }

    /// <summary>
    /// 0.19 阶段二之前的采样结构（旧平台视角）。
    /// </summary>
    private sealed record LegacySample(
        IReadOnlyList<CpuTimeSample> Cpu,
        double Load1,
        double Load5,
        double Load15,
        long BootTimeSeconds,
        double TimeSeconds,
        IReadOnlyList<MemorySample> Memory);
}
