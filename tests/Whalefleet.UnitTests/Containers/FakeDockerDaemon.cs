using System.Net;
using System.Text;
using System.Text.Json;

using Docker.DotNet;
using Docker.DotNet.NativeHttp;

using Whalefleet.Application.Abstractions;
using Whalefleet.Core.Hosts;

namespace Whalefleet.UnitTests.Containers;

/// <summary>
/// 只回应 <c>GET /containers/json</c> 的假 Docker 守护进程（回环 HTTP）。
/// </summary>
/// <remarks>
/// <para><b>为什么起一个假的守护进程而不是 mock <c>IDockerClient</c></b>：
/// 手写 <c>IDockerClient</c> 的假实现要实现十几个子接口（容器 / 镜像 / 网络 / 卷 /
/// 插件 / Swarm…），二百多行样板代码；而 <see cref="HttpListener"/> 只要几十行就能把
/// <c>GET /containers/json</c> 响应喂回去，还顺带覆盖了
/// <b>Docker.DotNet 的 HTTP 往返 + JSON 反序列化</b>——那恰恰是列表接口 P95 里
/// 与真实使用最接近的部分。mock 掉它等于把最贵的一段从测量里抹掉。</para>
///
/// <para><b>刻意不校验路径</b>：这些测试要的是「稳定的、可重复的响应」，
/// 多一层路由判断只会让测试变脆。所有 <c>/</c> 前缀的请求都返回同一份列表——
/// Docker.DotNet 会带 <c>/v1.42/containers/json</c> 这样的版本前缀。</para>
///
/// <para><b>响应体可以是随调用变化的</b>（<see cref="CallCount"/> + 工厂构造）：
/// 「端口顺序每次可能不同」这个 bug 正是要靠「同一个容器、两次请求、返回顺序不同」
/// 才能钉住——只给一份固定顺序的响应，测不出排序是否生效。</para>
/// </remarks>
internal sealed class FakeDockerDaemon : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Func<int, string> _bodyFactory;
    private readonly Func<HttpListenerRequest, (int Status, string Body)>? _responseFactory;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private int _callCount;

    /// <summary>
    /// 用固定响应体构造。
    /// </summary>
    /// <param name="body">每次请求都返回这一份 JSON。</param>
    public FakeDockerDaemon(string body)
        : this(_ => body)
    {
    }

    /// <summary>
    /// 用「随调用次数变化」的响应体工厂构造。
    /// </summary>
    /// <param name="bodyFactory">入参是已完成的调用次数（从 0 开始），返回该次要返回的 JSON。</param>
    public FakeDockerDaemon(Func<int, string> bodyFactory)
    {
        ArgumentNullException.ThrowIfNull(bodyFactory);

        _bodyFactory = bodyFactory;

        // 端口 0 = 让系统分配空闲端口，避免并行测试互相抢端口
        var port = FreeTcpPort();
        this.Endpoint = new Uri($"tcp://127.0.0.1:{port}");
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Start();

        _loop = Task.Run(this.ServeAsync);
    }

    /// <summary>
    /// 按请求返回状态码和响应体，用于验证认证头和失败路径。
    /// </summary>
    /// <param name="responseFactory">请求处理函数。</param>
    public FakeDockerDaemon(Func<HttpListenerRequest, (int Status, string Body)> responseFactory)
        : this(String.Empty)
    {
        _responseFactory = responseFactory;
    }

    /// <summary>
    /// 守护进程端点（交给 Docker.DotNet 客户端）。
    /// </summary>
    public Uri Endpoint { get; }

    /// <summary>
    /// 已处理的请求数。
    /// </summary>
    public int CallCount => Volatile.Read(ref _callCount);

    /// <summary>
    /// 最近一次请求的查询串（不含路径）。
    /// </summary>
    /// <remarks>
    /// <b>为什么需要它</b>：假守护进程刻意不校验路径（见文件头），
    /// 因此「过滤条件有没有真的下推到 Docker」只能靠**请求里带了什么**来验。
    /// 而这恰恰是「按 compose 项目过滤」最该守住的一点——
    /// 过滤若没下推，代价就是每次都把全机容器拉回来（见 <c>ContainerService.BuildFilters</c>）。
    /// </remarks>
    public string? LastQueryString => Volatile.Read(ref _lastQueryString);

    /// <summary>
    /// 最近一次请求的查询串。
    /// </summary>
    private string? _lastQueryString;

    /// <summary>
    /// 取一个空闲的 TCP 端口。
    /// </summary>
    /// <returns>端口号。</returns>
    private static int FreeTcpPort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        return port;
    }

    /// <summary>
    /// 回环 HTTP 服务循环。
    /// </summary>
    private async Task ServeAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                // 监听器已停止（测试收尾）
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            var index = Interlocked.Increment(ref _callCount) - 1;
            Volatile.Write(ref _lastQueryString, context.Request.Url?.Query);
            var response = _responseFactory?.Invoke(context.Request);
            var body = response?.Body ?? _bodyFactory(index);

            // ⚠️ **按标签过滤真实生效**：守护进程侧的过滤是索引级的，
            // 而「下推过滤」这件事如果只在测试里靠断言查询串来验，
            // 就漏掉了一半——「过滤串写对了，但守护进程根本没按它筛」同样会让结果全错。
            // 因此这里真的按 label 过滤一次，返回的条数与真实守护进程一致。
            body = ApplyLabelFilters(context.Request, body);

            context.Response.StatusCode = response?.Status ?? 200;
            var payload = Encoding.UTF8.GetBytes(body);
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = payload.Length;
            await context.Response.OutputStream.WriteAsync(payload).ConfigureAwait(false);
            context.Response.Close();
        }
    }

    /// <summary>
    /// 按请求里的 <c>filters</c> 过滤容器标签。
    /// </summary>
    /// <param name="request">请求。</param>
    /// <param name="body">响应体（容器数组的 JSON）。</param>
    /// <returns>过滤后的响应体。</returns>
    /// <remarks>
    /// <para>只支持 <c>label</c> 过滤，且只支持 <c>标签名</c> 与 <c>标签名=标签值</c> 两种写法
    /// （守护进程的真实语义）。<c>filters</c> 缺失或格式不认识时**原样返回**——
    /// 「假装过滤成功」比「不滤」更容易让人误判。</para>
    /// </remarks>
    private static string ApplyLabelFilters(HttpListenerRequest request, string body)
    {
        var filters = request.Url?.Query
            .TrimStart('?')
            .Split('&')
            .Select(part => part.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0] == "filters")
            .Select(pair => Uri.UnescapeDataString(pair[1]))
            .FirstOrDefault();

        if (String.IsNullOrEmpty(filters))
        {
            return body;
        }

        using var document = JsonDocument.Parse(filters);

        // ⚠️ `TryGetProperty` 只对对象有效，根不是对象时会直接抛异常。
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("label", out var labelFilter)
            || labelFilter.ValueKind != JsonValueKind.Object)
        {
            return body;
        }

        var predicates = new List<Func<JsonElement, bool>>();

        foreach (var entry in labelFilter.EnumerateObject())
        {
            var key = entry.Name;
            var separator = key.IndexOf('=', StringComparison.Ordinal);

            if (separator < 0)
            {
                predicates.Add(container =>
                    container.TryGetProperty("Labels", out var labels)
                    && labels.ValueKind == JsonValueKind.Object
                    && labels.TryGetProperty(key, out _));
            }
            else
            {
                var labelKey = key[..separator];
                var labelValue = key[(separator + 1)..];

                predicates.Add(container =>
                    container.TryGetProperty("Labels", out var labels)
                    && labels.ValueKind == JsonValueKind.Object
                    && labels.TryGetProperty(labelKey, out var value)
                    && value.GetString() == labelValue);
            }
        }

        if (predicates.Count == 0)
        {
            return body;
        }

        using var containers = JsonDocument.Parse(body);

        // ⚠️ **只对「容器数组」生效**：同一个假守护进程还会回应
        // `/volumes`（根是对象 `{ "Volumes": [...] }`）、`/networks` 等端点，
        // 而它们同样会带上 `filters` 查询串。对非数组的根直接原样返回——
        // 硬套 `EnumerateArray()` 会抛
        // `The requested operation requires an element of type 'Array'`，
        // 而那会表现为「某个与之无关的用例 1 分 40 秒后超时失败」，
        // 极难联想到是过滤辅助函数的问题。
        if (containers.RootElement.ValueKind != JsonValueKind.Array)
        {
            return body;
        }

        var kept = containers.RootElement
            .EnumerateArray()
            .Where(container => predicates.All(predicate => predicate(container)))
            .ToList();

        var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();

            foreach (var container in kept)
            {
                container.WriteTo(writer);
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        _listener.Close();

        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (HttpListenerException)
        {
            // 关闭监听器必然导致它抛异常，这不是失败
        }
        catch (ObjectDisposedException) when (_cts.IsCancellationRequested)
        {
            // 流式请求的客户端可能先结束，停止监听后响应对象已经释放。
        }

        _cts.Dispose();
    }
}

/// <summary>
/// 只实现「取客户端」的访问器，其余成员直接抛 <see cref="NotSupportedException"/>。
/// </summary>
/// <remarks>
/// 列表路径只会用到 <c>GetClientAsync</c>；其余成员显式抛异常而不是
/// 悄悄返回默认值——若将来这条路径改用了别的成员，测试会立刻炸在这里，
/// 而不是静默退化成一个「什么都没测」的绿测。
/// </remarks>
internal sealed class StubDockerHostAccessor(Uri endpoint) : IDockerHostAccessor
{
    /// <summary>
    /// 取一个指向假守护进程的客户端。
    /// </summary>
    /// <param name="hostId">主机标识（忽略）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>Docker 客户端。</returns>
    public async Task<IDockerClient> GetClientAsync(
        string hostId,
        CancellationToken cancellationToken = default)
    {
        // 包一层 async：Build() 返回具体类型 DockerClient，直接 return 会触发
        // Task<DockerClient> → Task<IDockerClient> 的协变转换报错
        await Task.CompletedTask.ConfigureAwait(false);

        return new DockerClientBuilder().WithEndpoint(endpoint)
            .WithTransportOptions(new NativeHttpTransportOptions
            {
                ConfigureHandler = handler => handler.UseProxy = false,
            }).Build();
    }

    /// <inheritdoc />
    public Task<DockerHost> ResolveAsync(
        string hostId,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Whalefleet.Core.Hosts.DockerHost.Register(
            Guid.Parse("10000000-0000-0000-0000-000000000002"),
            hostId,
            Whalefleet.Core.Hosts.DockerHostType.Socket,
            new Whalefleet.Core.Hosts.HostEndpoint("/var/run/docker.sock")));

    /// <inheritdoc />
    public Task<bool> TestConnectionAsync(
        DockerHostConnection connection,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    /// <inheritdoc />
    public void Invalidate(DockerHostConnection connection)
        => throw new NotSupportedException();
}
