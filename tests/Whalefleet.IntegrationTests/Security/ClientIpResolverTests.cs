using System.Net;

using FluentAssertions;

using Microsoft.AspNetCore.Http;

using Whalefleet.Api.Security;

using Xunit;

namespace Whalefleet.IntegrationTests.Security;

/// <summary>
/// <c>ClientIpResolver</c> 的 IP 取值与归一化测试。
/// </summary>
/// <remarks>
/// <para><b>为什么这条要有</b>：双栈监听（Docker 的 default bridge 就是 IPv6 socket）下，
/// TCP 对端的 IPv4 地址会以 <c>::ffff:a.b.c.d</c> 的形式出现。
/// 不归一化的话，审计页与登录限流里会出现 <c>::ffff:172.18.0.1</c> 这种读不懂的值，
/// 而同一个地址在别的部署形态下又是 <c>172.18.0.1</c>——同一个客户端，两个键。
/// 限流按 IP 分桶，两个键意味着同一客户端占两个桶，限额被悄悄放大一倍。</para>
/// <para><b>为什么放在集成测试项目</b>：<c>ClientIpResolver</c> 是 Api 层的 internal 类，
/// 而单测项目按约定不得引用 Api（见 AGENTS.md「分层依赖方向」）。</para>
/// </remarks>
public sealed class ClientIpResolverTests
{
    [Fact]
    public void Resolve_IPv4映射的IPv6_归一化成纯IPv4()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:172.18.0.1");

        ClientIpResolver.Resolve(context).Should().Be("172.18.0.1");
    }

    [Fact]
    public void Resolve_原生IPv4_原样返回()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.168.199.170");

        ClientIpResolver.Resolve(context).Should().Be("192.168.199.170");
    }

    [Fact]
    public void Resolve_原生IPv6_原样返回()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8::1");

        ClientIpResolver.Resolve(context).Should().Be("2001:db8::1");
    }

    [Fact]
    public void Resolve_取不到地址_返回unknown而不是空()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = null;

        // 限流器需要一个稳定的键；空值会让每次调用落到不同的键上而使限流失效。
        ClientIpResolver.Resolve(context).Should().Be(ClientIpResolver.Unknown);
    }

    [Fact]
    public void Resolve_上下文为空_抛出参数异常()
    {
        var act = () => ClientIpResolver.Resolve(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
