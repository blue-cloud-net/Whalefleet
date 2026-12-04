import { writeFile } from 'node:fs/promises'
import { renderNginxServer, renderTraefikLabels } from '../src/Whalefleet.UI/src/utils/reverse-proxy.ts'

const domain = 'app.example.com'
const nginx = renderNginxServer({ domain, upstream: 'app', port: 8080 })
const traefik = renderTraefikLabels({ domain, port: 8080, network: 'proxy', tlsResolver: 'le' })

await Promise.all([
  writeFile(new URL('../examples/reverse-proxy/nginx/app.generated.conf', import.meta.url), nginx + '\n'),
  writeFile(new URL('../examples/reverse-proxy/traefik/app.generated.labels.yml', import.meta.url), traefik + '\n')
])
