using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Whalefleet.Api.Agents;

internal sealed class AgentTls : IDisposable
{
    private readonly X509Certificate2? _authority;

    public AgentTls(string? authorityPem)
    {
        if (authorityPem is not null)
        {
            _authority = X509Certificate2.CreateFromPem(authorityPem);
            if (!_authority.Extensions
                    .OfType<X509BasicConstraintsExtension>()
                    .Any(extension => extension.CertificateAuthority))
            {
                _authority.Dispose();
                throw new ArgumentException("Agent 证书必须是 CA 证书", nameof(authorityPem));
            }
        }
    }

    public HttpMessageHandler ConfigureHandler(HttpMessageHandler handler)
    {
        if (handler is HttpClientHandler client)
        {
            client.AllowAutoRedirect = false;
            if (_authority is not null)
            {
                client.ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
                    this.Validate(cert, chain, errors);
            }
        }

        return handler;
    }

    public bool Validate(X509Certificate? certificate, X509Chain? source, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None && _authority is null)
        {
            return true;
        }

        if (_authority is null || certificate is not X509Certificate2 leaf
            || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0)
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(_authority);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1"));
        if (source is not null)
        {
            foreach (var element in source.ChainElements)
            {
                chain.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
        }

        return chain.Build(leaf);
    }

    public void Dispose() => _authority?.Dispose();
}
