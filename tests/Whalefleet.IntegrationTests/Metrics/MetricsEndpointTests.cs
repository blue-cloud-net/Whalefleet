using System.Net;
using System.Net.Http.Headers;

using FluentAssertions;

using Xunit;

namespace Whalefleet.IntegrationTests.Metrics;

/// <summary>
/// <c>GET /metrics</c> 的端到端测试（0.19.0）。
/// </summary>
/// <remarks>
/// <para>守护的是<b>采集端的契约</b>：Prometheus 抓这个端点，
/// 任何一个偏差（401 而不是 200、JSON 而不是文本、指标名写错）都会让采集<b>静默失败</b>——
/// Prometheus 只会记一条含糊的「抓取失败」，不会告诉你是哪一步错了。</para>
/// <para><b>注意</b>：<c>WithSetting</c> 是就地修改，因此每个用例都
/// <c>new ApiFactory()</c>，绝不共用类级 fixture。</para>
/// </remarks>
public sealed class MetricsEndpointTests
{
    private const string _token = "integration-metrics-token";

    [Fact]
    public async Task Metrics_WhenDisabled_ShouldReturn404()
    {
        // 默认关闭 ⇒ 端点根本不注册。
        // 暴露一个默认开启的采集端点等于默认泄露主机名与路由拓扑。
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/metrics");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// 开启采集端点却没配令牌时必须<b>启动即失败</b>。
    /// </summary>
    /// <remarks>
    /// <para>「永远 401」与「放行匿名」都不行：前者会让部署者以为端点已生效而其实一直抓不到数据
    /// （症状是采集端一条含糊的「抓取失败」），后者等于默认泄露主机名与路由拓扑。
    /// 启动即失败是唯一能让人立刻发现的口径。</para>
    /// <para>这条对应 roadmap 0.19.0 验收第 1 条的后半句。</para>
    /// </remarks>
    [Fact]
    public void EnabledWithoutToken_ShouldFailToStart()
    {
        using var factory = new ApiFactory()
            .WithSetting("Metrics:Enabled", "true");

        // CreateClient() 会同步构建宿主，因此启动期的异常在这里直接抛出。
        var act = () => factory.CreateClient();

        act.Should().Throw<InvalidOperationException>().WithMessage("*Metrics:Token*");
    }

    [Fact]
    public async Task Metrics_WhenTokenMissing_ShouldReturn401()
    {
        using var factory = new ApiFactory()
            .WithSetting("Metrics:Enabled", "true")
            .WithSetting("Metrics:Token", _token);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/metrics");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Metrics_WhenTokenWrong_ShouldReturn401()
    {
        using var factory = new ApiFactory()
            .WithSetting("Metrics:Enabled", "true")
            .WithSetting("Metrics:Token", _token);
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/metrics");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-token");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Metrics_WhenTokenCorrect_ShouldReturnPrometheusText()
    {
        using var factory = new ApiFactory()
            .WithSetting("Metrics:Enabled", "true")
            .WithSetting("Metrics:Token", _token);
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/metrics");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        response.Content.Headers.ContentType.CharSet.Should().Be("utf-8");
    }

    [Fact]
    public async Task Metrics_ShouldContainHttpRequestCounterWithRouteTemplateAndStatus()
    {
        using var factory = new ApiFactory()
            .WithSetting("Metrics:Enabled", "true")
            .WithSetting("Metrics:Token", _token);
        using var client = factory.CreateClient();

        // 先产生一次请求，让埋点有东西可写。
        (await client.GetAsync("/healthz")).EnsureSuccessStatusCode();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/metrics");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);

        using var response = await client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();

        raw.Should().Contain("whalefleet_node_http_requests_total");
        // 标签必须是路由模板与状态码，而不是原始路径。
        raw.Should().Contain("route=\"/healthz\"");
        raw.Should().Contain("status=\"200\"");
        raw.Should().Contain("method=\"GET\"");
    }

    [Fact]
    public async Task Metrics_ShouldContainHistogramWithInfBucket()
    {
        using var factory = new ApiFactory()
            .WithSetting("Metrics:Enabled", "true")
            .WithSetting("Metrics:Token", _token);
        using var client = factory.CreateClient();

        (await client.GetAsync("/healthz")).EnsureSuccessStatusCode();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/metrics");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);

        using var response = await client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();

        raw.Should().Contain("whalefleet_node_http_request_duration_seconds_bucket");
        raw.Should().Contain("le=\"+Inf\"");
        raw.Should().Contain("whalefleet_node_http_request_duration_seconds_sum");
        raw.Should().Contain("whalefleet_node_http_request_duration_seconds_count");
    }

    [Fact]
    public async Task Metrics_ShouldNotCountItself()
    {
        using var factory = new ApiFactory()
            .WithSetting("Metrics:Enabled", "true")
            .WithSetting("Metrics:Token", _token);
        using var client = factory.CreateClient();

        (await client.GetAsync("/healthz")).EnsureSuccessStatusCode();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/metrics");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);

        using var response = await client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();

        // 自指排除：采集器每抓一次就多一条样本，指标量随采集频率线性增长且毫无信息量。
        raw.Should().NotContain("route=\"/metrics\"");
    }
}
