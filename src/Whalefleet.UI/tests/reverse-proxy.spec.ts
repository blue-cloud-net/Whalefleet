import { describe, expect, it } from 'vitest'
import { renderNginxServer, renderTraefikLabels, tcpPorts } from '@/utils/reverse-proxy'

describe('reverse proxy configuration', () => {
  it('deduplicates internal TCP ports and excludes UDP mappings', () => {
    expect(tcpPorts([
      { protocol: 'tcp', containerPort: 8080 },
      { protocol: 'udp', containerPort: 53 },
      { protocol: 'tcp', containerPort: 8080 },
      { protocol: 'tcp', containerPort: 80 }
    ])).toEqual([80, 8080])
  })

  it('binds Traefik to the selected service port and shared network', () => {
    const result = renderTraefikLabels({
      domain: 'app.example.com', port: 8080, network: 'edge-net', tlsResolver: 'le'
    })
    expect(result).toContain('traefik.http.routers.app_example_com.service: "app_example_com"')
    expect(result).toContain('traefik.http.services.app_example_com.loadbalancer.server.port: "8080"')
    expect(result).toContain('traefik.docker.network: "edge-net"')
    expect(result).toContain('traefik.http.routers.app_example_com.tls.certresolver: "le"')
  })

  it('renders a WebSocket-capable nginx server with an IPv6 upstream', () => {
    const result = renderNginxServer({ domain: 'app.example.com', upstream: '[2001:db8::1]', port: 3000 })
    expect(result).toContain('proxy_pass http://[2001:db8::1]:3000;')
    expect(result).toContain('proxy_set_header Upgrade $http_upgrade;')
    expect(result).toMatch(/^map \$http_upgrade/)
  })

  it('rejects config syntax in user input and invalid ports', () => {
    expect(renderNginxServer({ domain: 'app.example.com', upstream: 'service; include other', port: 3000 })).toBeNull()
    expect(renderNginxServer({ domain: 'app.example.com', upstream: 'service', port: 65536 })).toBeNull()
    expect(renderTraefikLabels({ domain: 'example.com\nfoo', port: 80, network: '', tlsResolver: '' })).toBeNull()
  })
})
