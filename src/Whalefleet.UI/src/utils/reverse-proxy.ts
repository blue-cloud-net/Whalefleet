export interface ProxyEndpoint {
  domain: string
  port: string | number
}

const dnsLabel = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/i
const identifier = /^[a-z0-9][a-z0-9_.-]*$/i

function validHostname(value: string): boolean {
  return value.length <= 253 && value.split('.').every(label => dnsLabel.test(label))
}

export function tcpPorts(ports: readonly { protocol: string; containerPort: number }[]): number[] {
  return [...new Set(ports.filter(port => port.protocol === 'tcp').map(port => port.containerPort))]
    .sort((left, right) => left - right)
}

export function renderTraefikLabels(input: ProxyEndpoint & { network: string; tlsResolver: string }): string | null {
  const { domain, network, tlsResolver } = input
  const port = normalizePort(input.port)
  if (!validHostname(domain) || !port || (network && !identifier.test(network))
    || (tlsResolver && !identifier.test(tlsResolver))) return null

  const name = domain.toLowerCase().replace(/\./g, '_')
  const router = `traefik.http.routers.${name}`
  const service = `traefik.http.services.${name}`
  const labels = [
    'labels:',
    '  traefik.enable: "true"',
    `  ${router}.rule: "Host(\`${domain.toLowerCase()}\`)"`,
    `  ${router}.service: "${name}"`,
    `  ${router}.entrypoints: "${tlsResolver ? 'websecure' : 'web'}"`,
    `  ${service}.loadbalancer.server.port: "${port}"`
  ]
  if (network) labels.push(`  traefik.docker.network: "${network}"`)
  if (tlsResolver) labels.push(`  ${router}.tls: "true"`, `  ${router}.tls.certresolver: "${tlsResolver}"`)
  return labels.join('\n')
}

function normalizePort(value: string | number): number | null {
  if (!/^\d{1,5}$/.test(String(value))) return null
  const port = Number(value)
  return port >= 1 && port <= 65535 ? port : null
}

function nginxUpstream(value: string): string | null {
  if (validHostname(value)) return value.toLowerCase()
  if (!/^\[[0-9a-f:.]+\]$/i.test(value)) return null
  try {
    return new URL(`http://${value}`).hostname
  } catch {
    return null
  }
}

export function renderNginxServer(input: ProxyEndpoint & { upstream: string }): string | null {
  const port = normalizePort(input.port)
  const host = nginxUpstream(input.upstream)
  if (!validHostname(input.domain) || !port || !host) return null
  const upgrade = `$wf_upgrade_${input.domain.toLowerCase().replace(/-/g, '_h_').replace(/\./g, '_')}`

  return `map $http_upgrade ${upgrade} {
    default upgrade;
    ''      close;
}

server {
    listen 80;
    server_name ${input.domain.toLowerCase()};

    location / {
        proxy_pass http://${host}:${port};
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection ${upgrade};
        proxy_buffering off;
    }
}`
}
