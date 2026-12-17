using System.Diagnostics;
using System.Globalization;

using Microsoft.AspNetCore.Routing;

using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Api.Middleware;

/// <summary>
/// HTTP 埋点中间件：记录请求数与耗时。
/// </summary>
/// <remarks>
/// <para><b>为什么在 <c>Response.OnStarting</c> 里记录，而不是在 <c>await next()</c> 之后</b>：
/// <list type="number">
/// <item><b>5xx 的状态码</b>：异常处理中间件在本中间件<b>之外</b>（管道铁律要求它在最外层），
/// 它要等到异常从内层冒出来才把响应改写成 500。若在 <c>await next()</c> 之后读状态码，
/// 读到的仍是尚未被改写的 200 ⇒ <c>status</c> 标签会把所有错误请求都记成 200，
/// 而面板上的「错误率」永远是 0。</item>
/// <item><b>长连接</b>：SignalR Hub 与交互式终端（<c>/ws</c>）的请求会一直挂着直到连接关闭。
/// 用整段耗时入桶会往延迟直方图里灌入几十分钟的观测值，把面板彻底毁掉。
/// <c>OnStarting</c> 在响应头发出时触发，也就是「首字节时间」——对长连接而言是毫秒级。</item>
/// </list></para>
/// <para><b>路由模板必须在端点执行完之后读</b>：<c>HttpContext.GetEndpoint()</c>
/// 在更早的时机读可能拿到 <see langword="null"/> ⇒ 全部请求的 <c>route</c> 都变成
/// <c>unmatched</c>，而「路由模板低基数」用例会以<b>错误的原因</b>失败（它以为路由被合并了）。
/// <c>OnStarting</c> 天然满足这一点——它一定发生在端点产出响应之后。</para>
/// <para><b>代价：响应从未发出的请求不会被计数</b>（客户端主动断开、或异常处理本身失败）。
/// 这是刻意的取舍——宁可少计一条，也不能把 5xx 记成 200。</para>
/// <para><b>自指排除</b>：<c>/metrics</c> 自身的请求不计入——
/// 否则采集器每抓一次就多一条样本，指标量随采集频率线性增长且毫无信息量。</para>
/// <para><b>埋点失败绝不影响业务</b>：所有写入都包在 try/catch 里，只记 Debug。</para>
/// </remarks>
public sealed class MetricsInstrumentationMiddleware
{
    private const string _metricsPath = "/metrics";

    private readonly RequestDelegate _next;
    private readonly IMetricsRegistry _registry;
    private readonly ILogger<MetricsInstrumentationMiddleware> _logger;

    /// <summary>
    /// 初始化中间件。
    /// </summary>
    /// <param name="next">下一段管道。</param>
    /// <param name="registry">指标仓储。</param>
    /// <param name="logger">日志。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public MetricsInstrumentationMiddleware(
        RequestDelegate next,
        IMetricsRegistry registry,
        ILogger<MetricsInstrumentationMiddleware> logger)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(logger);

        _next = next;
        _registry = registry;
        _logger = logger;
    }

    /// <summary>
    /// 执行管道并记录指标。
    /// </summary>
    /// <param name="context">当前请求上下文。</param>
    /// <returns>任务。</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (IsMetricsRequest(context))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        long start = Stopwatch.GetTimestamp();

        // 响应头发出前触发：此时状态码已定，长连接也不会把耗时撑爆。
        // 回调只触发一次，因此不会重复计数。
        context.Response.OnStarting(() =>
        {
            this.Record(context, Stopwatch.GetElapsedTime(start));
            return Task.CompletedTask;
        });

        await _next(context).ConfigureAwait(false);
    }

    private void Record(HttpContext context, TimeSpan elapsed)
    {
        try
        {
            string method = context.Request.Method;
            string route = ResolveRoute(context);
            string status = context.Response.StatusCode.ToString(CultureInfo.InvariantCulture);

            _registry.IncrementCounter(
                MetricNames.HttpRequestsTotal,
                MetricLabels.Create(
                    (MetricNames.LabelMethod, method),
                    (MetricNames.LabelRoute, route),
                    (MetricNames.LabelStatus, status)));

            _registry.RecordHistogram(
                MetricNames.HttpRequestDurationSeconds,
                MetricLabels.Create(
                    (MetricNames.LabelMethod, method),
                    (MetricNames.LabelRoute, route)),
                elapsed.TotalSeconds);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "写入 HTTP 指标失败（指标是旁路，不影响业务请求）。");
        }
    }

    private static bool IsMetricsRequest(HttpContext context)
    {
        PathString path = context.Request.Path;
        return path.HasValue && String.Equals(path.Value, _metricsPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 取路由模板（而不是原始路径）。
    /// </summary>
    /// <remarks>
    /// 原始路径含主机名、容器 ID 等高基数片段 ⇒ 用它当标签会把采集端撑爆。
    /// 没有匹配到端点时用固定值 <c>unmatched</c>。
    /// </remarks>
    private static string ResolveRoute(HttpContext context)
    {
        RouteEndpoint? endpoint = context.GetEndpoint() as RouteEndpoint;
        string? pattern = endpoint?.RoutePattern?.RawText;

        if (String.IsNullOrEmpty(pattern))
        {
            return MetricNames.UnmatchedRoute;
        }

        return pattern.StartsWith('/') ? pattern : String.Concat("/", pattern);
    }
}
