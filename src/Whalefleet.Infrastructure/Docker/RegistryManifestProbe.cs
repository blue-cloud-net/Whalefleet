using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Whalefleet.Application.Abstractions;
using Whalefleet.Application.Images;

namespace Whalefleet.Infrastructure.Docker;

/// <summary>
/// 仓库清单探测的实现：走 Registry HTTP API V2 的
/// <c>HEAD /v2/&lt;name&gt;/manifests/&lt;tag&gt;</c>。
/// </summary>
/// <remarks>
/// <para><b>只发 HEAD，不拉层</b>：响应头 <c>Docker-Content-Digest</c> 就是清单摘要。
/// 走 <c>docker pull</c> 检查更新会真的拉下几百 MB，而这一步只该问一个
/// 「现在指向哪个摘要」。</para>
/// <para><b>认证三态</b>：公开镜像 200 直接返回；私有镜像先 401 + <c>WWW-Authenticate</c>
/// 挑战，此时按 <c>realm</c> 换令牌（Bearer）或直接带 Basic 重试。
/// 令牌只活在一次调用内，<b>不进日志、不进响应</b>。</para>
/// <para><b>镜像加速器</b>：Docker Hub 在部分网络下直连会被限流（<c>429</c>）。
/// 这里先把请求打到守护进程自己配的镜像（<c>/info</c> 的 <c>RegistryConfig.Mirrors</c>），
/// 拿到摘要就结束——<b>从守护进程读而不是读容器里的 <c>/etc/docker/daemon.json</c></b>：
/// 那条路径在「远程主机」场景下根本读不到，而 <c>/info</c> 是跨主机的。</para>
/// <para><b>异常一律吞成结论</b>：探测失败是结果，不是程序错误——
/// 一次网络抖动不该让整个扫描中断。</para>
/// </remarks>
internal sealed class RegistryManifestProbe : IRegistryManifestProbe
{
    /// <summary>
    /// 单次探测超时（秒）。
    /// </summary>
    /// <remarks>
    /// 取 8 秒：扫描按周期跑，挂住一个请求就会拖住后面的全部策略。
    /// </remarks>
    private const int _timeoutSeconds = 8;

    /// <summary>
    /// 清单的 Accept 头：把几种主流类型都列上，否则部分仓库会退回
    /// 老式 schema 1（那种响应没有 <c>Docker-Content-Digest</c>）。
    /// </summary>
    private const string _manifestAccept =
        "application/vnd.oci.image.index.v1+json, "
        + "application/vnd.docker.distribution.manifest.list.v2+json, "
        + "application/vnd.oci.image.manifest.v1+json, "
        + "application/vnd.docker.distribution.manifest.v2+json";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IRepositoryCredentialResolver _credentials;
    private readonly IOptions<ImageUpdatesOptions> _options;
    private readonly ILogger<RegistryManifestProbe> _logger;

    /// <summary>
    /// 初始化探测器。
    /// </summary>
    /// <param name="httpClientFactory">HTTP 客户端工厂。</param>
    /// <param name="credentials">仓库凭据解析。</param>
    /// <param name="options">镜像更新选项。</param>
    /// <param name="logger">日志。</param>
    /// <exception cref="ArgumentNullException">任一依赖为 <see langword="null"/>。</exception>
    public RegistryManifestProbe(
        IHttpClientFactory httpClientFactory,
        IRepositoryCredentialResolver credentials,
        IOptions<ImageUpdatesOptions> options,
        ILogger<RegistryManifestProbe> logger)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _httpClientFactory = httpClientFactory;
        _credentials = credentials;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<RegistryProbeResult> ProbeAsync(
        string repository,
        string tag,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

        var target = RegistryRepositoryPath.From(repository);

        try
        {
            // 1) 加速器（仅 Docker Hub 有意义）：拿到摘要就结束，省一次跨境往返。
            if (String.Equals(
                    target.ServerAddress,
                    ImageReference.DockerHubServerAddress,
                    StringComparison.OrdinalIgnoreCase))
            {
                foreach (var mirror in this.ResolveMirrors())
                {
                    var mirrored = await this.ProbeHostAsync(
                        mirror,
                        target.Repository,
                        tag,
                        useCredentials: false,
                        cancellationToken).ConfigureAwait(false);

                    if (mirrored.Succeeded)
                    {
                        return mirrored;
                    }
                }
            }

            // 2) 主仓库：带凭据，走完整的挑战流程。
            return await this.ProbeHostAsync(
                $"https://{target.ServerAddress}",
                target.Repository,
                tag,
                useCredentials: true,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new RegistryProbeResult(RegistryProbeStatus.Unreachable, Message: "探测超时");
        }
        catch (HttpRequestException error)
        {
            _logger.LogDebug(error, "探测 {Repository}:{Tag} 时仓库不可达", repository, tag);

            return new RegistryProbeResult(
                RegistryProbeStatus.Unreachable,
                Message: "无法连接仓库");
        }
    }

    /// <inheritdoc />
    public async Task<RegistryPublishedAtResult> ProbePublishedAtAsync(
        string repository,
        string tag,
        string? os = null,
        string? architecture = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

        var target = RegistryRepositoryPath.From(repository);

        try
        {
            // 1) 加速器（仅 Docker Hub 有意义）：与摘要探测同一个顺序。
            if (String.Equals(
                    target.ServerAddress,
                    ImageReference.DockerHubServerAddress,
                    StringComparison.OrdinalIgnoreCase))
            {
                foreach (var mirror in this.ResolveMirrors())
                {
                    var mirrored = await this.ProbePublishedAtOnHostAsync(
                        mirror,
                        target.Repository,
                        tag,
                        os,
                        architecture,
                        useCredentials: false,
                        cancellationToken).ConfigureAwait(false);

                    if (mirrored.Succeeded)
                    {
                        return mirrored;
                    }
                }
            }

            // 2) 主仓库：带凭据，走完整的挑战流程。
            return await this.ProbePublishedAtOnHostAsync(
                $"https://{target.ServerAddress}",
                target.Repository,
                tag,
                os,
                architecture,
                useCredentials: true,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new RegistryPublishedAtResult(Message: "探测超时");
        }
        catch (JsonException error)
        {
            _logger.LogDebug(error, "解析 {Repository}:{Tag} 的镜像清单失败", repository, tag);

            return new RegistryPublishedAtResult(Message: "仓库返回的清单无法解析");
        }
        catch (HttpRequestException error)
        {
            _logger.LogDebug(error, "读取 {Repository}:{Tag} 的发布时间时仓库不可达", repository, tag);

            return new RegistryPublishedAtResult(Message: "无法连接仓库");
        }
    }

    /// <summary>
    /// 对某个具体主机执行一次清单探测（含挑战重试）。
    /// </summary>
    /// <param name="baseAddress">主机基址（含协议）。</param>
    /// <param name="repository">仓库路径（已归一化）。</param>
    /// <param name="tag">标签。</param>
    /// <param name="useCredentials">是否允许带仓库凭据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测结论。</returns>
    private async Task<RegistryProbeResult> ProbeHostAsync(
        string baseAddress,
        string repository,
        string tag,
        bool useCredentials,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(_timeoutSeconds);

        var manifestUrl = $"{baseAddress.TrimEnd('/')}/v2/{repository}/manifests/{Uri.EscapeDataString(tag)}";

        (string? User, string? Password) credentials = (null, null);

        if (useCredentials)
        {
            var resolved = await _credentials
                .ResolveCredentialAsync(new Uri(baseAddress).Host, cancellationToken)
                .ConfigureAwait(false);

            if (resolved is not null)
            {
                credentials = (resolved.Username, resolved.Password);
            }
        }

        var exchange = await this.ExchangeAsync(
            client,
            HttpMethod.Head,
            manifestUrl,
            credentials,
            cancellationToken,
            _manifestAccept).ConfigureAwait(false);

        using var response = exchange.Response;

        // 换过令牌的那一次：**只有「拿到了」与「没有这个标签」是有结论的**，
        // 其余（含 429）一律归到「未授权」——自建仓库只收 Basic 时会一直 401，
        // 那时提示「仓库拒绝了当前凭据」才是对的。
        if (exchange.Retried)
        {
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return ReadDigest(response);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new RegistryProbeResult(
                    RegistryProbeStatus.NotFound,
                    Message: "仓库里没有这个镜像或标签");
            }

            return Unauthorized(credentials);
        }

        if (response.StatusCode == HttpStatusCode.OK)
        {
            return ReadDigest(response);
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new RegistryProbeResult(
                RegistryProbeStatus.NotFound,
                Message: "仓库里没有这个镜像或标签");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return new RegistryProbeResult(
                RegistryProbeStatus.RateLimited,
                Message: "仓库限流（请稍后重试或配置仓库凭据）");
        }

        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            return new RegistryProbeResult(
                RegistryProbeStatus.Unreachable,
                Message: $"仓库返回 {(int)response.StatusCode}");
        }

        return Unauthorized(credentials);
    }

    /// <summary>
    /// 「仓库没给过」与「仓库不认你」这两句提示。
    /// </summary>
    /// <param name="credentials">仓库凭据。</param>
    /// <returns>探测结论。</returns>
    private static RegistryProbeResult Unauthorized((string? User, string? Password) credentials) =>
        new(
            RegistryProbeStatus.Unauthorized,
            Message: credentials.User is null
                ? "仓库要求授权，尚未配置该仓库的凭据"
                : "仓库拒绝了当前凭据");

    /// <summary>
    /// 对某个具体主机取镜像的发布时间。
    /// </summary>
    /// <param name="baseAddress">主机基址（含协议）。</param>
    /// <param name="repository">仓库路径（已归一化）。</param>
    /// <param name="tag">标签。</param>
    /// <param name="os">目标平台操作系统。</param>
    /// <param name="architecture">目标平台架构。</param>
    /// <param name="useCredentials">是否允许带仓库凭据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测结果。</returns>
    /// <remarks>
    /// <para><b>三步</b>：① 取清单（<c>GET /v2/&lt;name&gt;/manifests/&lt;tag&gt;</c>）；
    /// ② 从清单里拿到<b>镜像配置</b>的摘要；③ 取那个 blob，
    /// 它里面的 <c>created</c> 就是发布时间。</para>
    /// <para><b>多架构镜像要多走一步</b>：索引（index）自己<b>没有</b>配置，
    /// 得先挑一份子清单（按目标平台），再从子清单里拿配置摘要。</para>
    /// <para><b>令牌可以复用</b>：清单与 blob 属于同一个仓库、同一个作用域，
    /// 换到的令牌对 blob 同样有效——不必再挑战一次。</para>
    /// </remarks>
    private async Task<RegistryPublishedAtResult> ProbePublishedAtOnHostAsync(
        string baseAddress,
        string repository,
        string tag,
        string? os,
        string? architecture,
        bool useCredentials,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(_timeoutSeconds);

        (string? User, string? Password) credentials = (null, null);

        if (useCredentials)
        {
            var resolved = await _credentials
                .ResolveCredentialAsync(new Uri(baseAddress).Host, cancellationToken)
                .ConfigureAwait(false);

            if (resolved is not null)
            {
                credentials = (resolved.Username, resolved.Password);
            }
        }

        var root = baseAddress.TrimEnd('/');
        var manifestUrl = $"{root}/v2/{repository}/manifests/{Uri.EscapeDataString(tag)}";

        var exchange = await this.ExchangeAsync(
            client,
            HttpMethod.Get,
            manifestUrl,
            credentials,
            cancellationToken,
            _manifestAccept).ConfigureAwait(false);

        using (exchange.Response)
        {
            if (exchange.Response.StatusCode != HttpStatusCode.OK)
            {
                return new RegistryPublishedAtResult(Message: DescribeStatus(exchange.Response.StatusCode));
            }

            var manifest = await exchange.Response.Content
                .ReadFromJsonAsync<ManifestPayload>(cancellationToken)
                .ConfigureAwait(false);

            var configDigest = manifest?.Config?.Digest;
            var token = exchange.Token;

            // 多架构索引：清单本身没有配置，得先挑一份子清单。
            if (manifest?.Manifests is { Length: > 0 } entries)
            {
                var entry = SelectPlatformEntry(entries, os, architecture);

                if (entry?.Digest is null)
                {
                    return new RegistryPublishedAtResult(Message: "仓库没有可用的清单");
                }

                var childUrl = $"{root}/v2/{repository}/manifests/{entry.Digest}";

                var child = await this.ExchangeAsync(
                    client,
                    HttpMethod.Get,
                    childUrl,
                    credentials,
                    cancellationToken,
                    _manifestAccept,
                    token).ConfigureAwait(false);

                using (child.Response)
                {
                    if (child.Response.StatusCode != HttpStatusCode.OK)
                    {
                        return new RegistryPublishedAtResult(Message: DescribeStatus(child.Response.StatusCode));
                    }

                    var payload = await child.Response.Content
                        .ReadFromJsonAsync<ManifestPayload>(cancellationToken)
                        .ConfigureAwait(false);

                    configDigest = payload?.Config?.Digest;
                    token = child.Token ?? token;
                }
            }

            if (String.IsNullOrWhiteSpace(configDigest))
            {
                return new RegistryPublishedAtResult(Message: "仓库未返回镜像配置");
            }

            // 镜像配置那个 blob 里才有 created。
            var blobUrl = $"{root}/v2/{repository}/blobs/{configDigest}";

            var blob = await this.ExchangeAsync(
                client,
                HttpMethod.Get,
                blobUrl,
                credentials,
                cancellationToken,
                accept: null,
                token: token).ConfigureAwait(false);

            using (blob.Response)
            {
                if (blob.Response.StatusCode != HttpStatusCode.OK)
                {
                    return new RegistryPublishedAtResult(Message: DescribeStatus(blob.Response.StatusCode));
                }

                var config = await blob.Response.Content
                    .ReadFromJsonAsync<ImageConfigPayload>(cancellationToken)
                    .ConfigureAwait(false);

                var created = ParseTimestamp(config?.Created);

                return created is null
                    ? new RegistryPublishedAtResult(Message: "镜像配置里没有构建时间")
                    : new RegistryPublishedAtResult(created);
            }
        }
    }

    /// <summary>
    /// 发一次请求；遇 <c>401</c> 时按挑战头换令牌再试一次。
    /// </summary>
    /// <param name="client">HTTP 客户端。</param>
    /// <param name="method">请求方法。</param>
    /// <param name="url">请求地址。</param>
    /// <param name="credentials">仓库凭据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="accept">Accept 头；<see langword="null"/> 表示不带。</param>
    /// <param name="token">已有的 Bearer 令牌；<see langword="null"/> 表示不带。</param>
    /// <returns>交换结果（响应由调用方释放）。</returns>
    /// <remarks>
    /// <b>挑战流程抽到这里</b>：摘要探测（HEAD）与发布时间探测（GET 清单 + GET blob）
    /// 走的是同一套鉴权——凭据、挑战头、令牌作用域全一样，
    /// 写两遍的话，换令牌那套逻辑迟早只改一处。
    /// </remarks>
    private async Task<RegistryExchange> ExchangeAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        (string? User, string? Password) credentials,
        CancellationToken cancellationToken,
        string? accept = null,
        string? token = null)
    {
        var response = await SendAsync(client, method, url, credentials, cancellationToken, token, accept)
            .ConfigureAwait(false);

        // 已经带着令牌还不给过 → 就是没权限，不再折腾。
        if (token is not null || response.StatusCode != HttpStatusCode.Unauthorized)
        {
            return new RegistryExchange(response, token, Retried: false);
        }

        var challenge = RegistryAuthChallenge.TryParse(
            response.Headers.WwwAuthenticate.ToString());

        // Bearer 挑战：换令牌再试一次。
        //
        // ⚠️ **没有配置凭据时也要换**：Docker Hub 对公开镜像同样回 401 +
        // Bearer 挑战，只是这次令牌是**匿名**的（`auth.docker.io/token` 不带
        // Basic 也能签发）。早先的写法把整段挑战流程挂在
        // `credentials.User is not null` 之下，于是公开镜像一律落到
        // 「仓库要求授权」——那是**结论错误**，不是仓库真的不给看。
        // 自建仓库若只收 Basic，则换到令牌后仍会回 401，落到下面的 Unauthorized，
        // 那时提示才是对的。
        if (challenge?.Scope is not null && challenge.Realm is not null)
        {
            var issued = await this.RequestTokenAsync(challenge, credentials, cancellationToken)
                .ConfigureAwait(false);

            if (issued is not null)
            {
                response.Dispose();

                var authorized = await SendAsync(client, method, url, credentials, cancellationToken, issued, accept)
                    .ConfigureAwait(false);

                return new RegistryExchange(authorized, issued, Retried: true);
            }
        }

        return new RegistryExchange(response, null, Retried: false);
    }

    /// <summary>
    /// 发送请求（可带 Basic 凭据与 Bearer 令牌）。
    /// </summary>
    /// <param name="client">HTTP 客户端。</param>
    /// <param name="method">请求方法。</param>
    /// <param name="url">请求地址。</param>
    /// <param name="credentials">仓库凭据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="token">Bearer 令牌；<see langword="null"/> 表示不带。</param>
    /// <param name="accept">Accept 头；<see langword="null"/> 表示不带。</param>
    /// <returns>响应（调用方负责释放）。</returns>
    private static Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        (string? User, string? Password) credentials,
        CancellationToken cancellationToken,
        string? token = null,
        string? accept = null)
    {
        var request = new HttpRequestMessage(method, url);

        if (accept is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept", accept);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        else if (credentials.User is not null && credentials.Password is not null)
        {
            var basic = Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes($"{credentials.User}:{credentials.Password}"));

            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        }

        return client.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// 按挑战头换取 Bearer 令牌。
    /// </summary>
    /// <param name="challenge">挑战头解析结果。</param>
    /// <param name="credentials">仓库凭据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>令牌；换不到时返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>口令只进请求，不进日志</b>：日志里只有主机与仓库路径。
    /// </remarks>
    private async Task<string?> RequestTokenAsync(
        RegistryAuthChallenge challenge,
        (string? User, string? Password) credentials,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(_timeoutSeconds);

        var query = new List<string> { $"scope={Uri.EscapeDataString(challenge.Scope!)}" };

        if (!String.IsNullOrWhiteSpace(challenge.Service))
        {
            query.Add($"service={Uri.EscapeDataString(challenge.Service)}");
        }

        var separator = challenge.Realm!.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        var url = $"{challenge.Realm}{separator}{String.Join('&', query)}";

        var request = new HttpRequestMessage(HttpMethod.Get, url);

        if (credentials.User is not null && credentials.Password is not null)
        {
            var basic = Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes($"{credentials.User}:{credentials.Password}"));

            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        }

        try
        {
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }

            var payload = await response.Content
                .ReadFromJsonAsync<TokenPayload>(cancellationToken)
                .ConfigureAwait(false);

            return String.IsNullOrWhiteSpace(payload?.Token) ? null : payload.Token;
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException)
        {
            _logger.LogDebug(error, "换取仓库令牌失败");

            return null;
        }
    }

    /// <summary>
    /// 从响应头读摘要。
    /// </summary>
    /// <param name="response">响应。</param>
    /// <returns>探测结论。</returns>
    private static RegistryProbeResult ReadDigest(HttpResponseMessage response)
    {
        var digest = response.Headers.TryGetValues("Docker-Content-Digest", out var values)
            ? values.FirstOrDefault()
            : null;

        return String.IsNullOrWhiteSpace(digest)
            ? new RegistryProbeResult(
                RegistryProbeStatus.Unreachable,
                Message: "仓库未返回清单摘要（可能是 schema 1 仓库）")
            : new RegistryProbeResult(RegistryProbeStatus.Digest, digest!.Trim());
    }

    /// <summary>
    /// 在多架构索引里挑目标平台那一份清单。
    /// </summary>
    /// <param name="entries">索引里的清单条目。</param>
    /// <param name="os">目标平台操作系统。</param>
    /// <param name="architecture">目标平台架构。</param>
    /// <returns>选中的条目；没有可用条目时返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// 挑不出完全匹配的就退回第一份——<b>各平台的发布时间通常是一样的</b>
    /// （同一轮 buildx 出来的镜像是一个构建），挑错的代价只是差几分钟；
    /// 而挑不到任何一份时给不出时间，比给个错的更糟。
    /// </remarks>
    private static ManifestEntryPayload? SelectPlatformEntry(
        ManifestEntryPayload[] entries,
        string? os,
        string? architecture)
    {
        if (!String.IsNullOrWhiteSpace(os) || !String.IsNullOrWhiteSpace(architecture))
        {
            var matched = entries.FirstOrDefault(entry =>
                (String.IsNullOrWhiteSpace(os)
                    || String.Equals(entry.Platform?.Os, os, StringComparison.OrdinalIgnoreCase))
                && (String.IsNullOrWhiteSpace(architecture)
                    || String.Equals(entry.Platform?.Architecture, architecture, StringComparison.OrdinalIgnoreCase)));

            if (matched is not null)
            {
                return matched;
            }
        }

        return entries.FirstOrDefault();
    }

    /// <summary>
    /// 解析镜像配置里的 <c>created</c>。
    /// </summary>
    /// <param name="text">原始文本（RFC 3339）。</param>
    /// <returns>时刻；解析不出来时返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>纳秒精度要先截</b>：Docker 的镜像配置写的是 RFC 3339 nano-seconds
    /// （小数点后 9 位），而 BCL 只吃 7 位——多出来的位会让整条解析直接失败，
    /// 于是「有发布时间」变成「查不到」。因此先按原样试一次，失败再把小数截到 7 位。
    /// </remarks>
    private static DateTimeOffset? ParseTimestamp(string? text)
    {
        if (String.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, _timestampStyles, out var parsed))
        {
            return parsed;
        }

        var truncated = TruncateFraction(text);

        return DateTimeOffset.TryParse(truncated, CultureInfo.InvariantCulture, _timestampStyles, out var fallback)
            ? fallback
            : null;
    }

    /// <summary>
    /// 解析用的样式：无时区偏移的按 UTC 算，结果统一成 UTC。
    /// </summary>
    private const DateTimeStyles _timestampStyles =
        DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;

    /// <summary>
    /// 把小数秒截到 7 位（微秒）。
    /// </summary>
    /// <param name="text">原始文本。</param>
    /// <returns>截断后的文本；小数位本来就够短时原样返回。</returns>
    private static string TruncateFraction(string text)
    {
        var dot = text.IndexOf('.', StringComparison.Ordinal);

        if (dot < 0)
        {
            return text;
        }

        var end = dot + 1;

        while (end < text.Length && Char.IsAsciiDigit(text[end]))
        {
            end++;
        }

        if (end - dot - 1 <= 7)
        {
            return text;
        }

        return String.Concat(text.AsSpan(0, dot + 8), text.AsSpan(end));
    }

    /// <summary>
    /// 把响应状态码翻成一句人话。
    /// </summary>
    /// <param name="status">响应状态码。</param>
    /// <returns>说明。</returns>
    private static string DescribeStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.NotFound => "仓库里没有这个镜像或标签",
        HttpStatusCode.TooManyRequests => "仓库限流（请稍后重试或配置仓库凭据）",
        HttpStatusCode.Unauthorized => "仓库要求授权",
        _ => $"仓库返回 {(int)status}",
    };

    /// <summary>
    /// 解析需要尝试的镜像加速器地址。
    /// </summary>
    /// <returns>基址列表（含协议）；未配置时为空。</returns>
    private List<string> ResolveMirrors()
    {
        var mirrors = new List<string>();

        foreach (var entry in _options.Value.RegistryMirrors)
        {
            if (String.IsNullOrWhiteSpace(entry))
            {
                continue;
            }

            var trimmed = entry.Trim().TrimEnd('/');

            mirrors.Add(
                trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? trimmed
                    : $"https://{trimmed}");
        }

        return mirrors;
    }

    /// <summary>
    /// 令牌端点的响应体（只取 <c>token</c>）。
    /// </summary>
    private sealed record TokenPayload(
        [property: JsonPropertyName("token")] string? Token);

    /// <summary>
    /// 一次请求交换的结果。
    /// </summary>
    /// <param name="Response">响应（调用方负责释放）。</param>
    /// <param name="Token">换到的 Bearer 令牌；<see langword="null"/> 表示没有。</param>
    /// <param name="Retried">是否换过令牌再试了一次。</param>
    private sealed record RegistryExchange(
        HttpResponseMessage Response,
        string? Token,
        bool Retried);

    /// <summary>
    /// 清单响应（schema 2 / OCI，多架构时是索引）。
    /// </summary>
    /// <param name="Config">镜像配置（索引里没有这一项）。</param>
    /// <param name="Manifests">索引里的子清单（普通清单里没有这一项）。</param>
    private sealed record ManifestPayload(
        [property: JsonPropertyName("config")] ManifestConfigPayload? Config,
        [property: JsonPropertyName("manifests")] ManifestEntryPayload[]? Manifests);

    /// <summary>
    /// 清单里的镜像配置引用。
    /// </summary>
    /// <param name="Digest">镜像配置 blob 的摘要。</param>
    private sealed record ManifestConfigPayload(
        [property: JsonPropertyName("digest")] string? Digest);

    /// <summary>
    /// 索引里的一份子清单。
    /// </summary>
    /// <param name="Digest">子清单摘要。</param>
    /// <param name="Platform">子清单对应的平台。</param>
    private sealed record ManifestEntryPayload(
        [property: JsonPropertyName("digest")] string? Digest,
        [property: JsonPropertyName("platform")] PlatformPayload? Platform);

    /// <summary>
    /// 清单的适用平台。
    /// </summary>
    /// <param name="Os">操作系统。</param>
    /// <param name="Architecture">架构。</param>
    private sealed record PlatformPayload(
        [property: JsonPropertyName("os")] string? Os,
        [property: JsonPropertyName("architecture")] string? Architecture);

    /// <summary>
    /// 镜像配置（只取 <c>created</c>）。
    /// </summary>
    /// <param name="Created">
    /// 构建时刻的原始文本。
    /// </param>
    /// <remarks>
    /// <b>按字符串收</b>：Docker 写的是 RFC 3339 nano-seconds（9 位小数），
    /// 直接交给 JSON 反序列化器会在小数位上失败。
    /// </remarks>
    private sealed record ImageConfigPayload(
        [property: JsonPropertyName("created")] string? Created);
}
