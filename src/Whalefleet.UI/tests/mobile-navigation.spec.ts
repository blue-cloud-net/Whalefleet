import { afterEach, describe, expect, it } from 'vitest'
import { mobileHostTarget, mobileResourceParent, readMobileHost, rememberMobileHost } from '../src/utils/mobile-navigation'

describe('mobile resource navigation', () => {
  afterEach(() => rememberMobileHost())

  it('retains the resource category but drops the previous host’s resource identity', () => {
    expect(mobileHostTarget('other', mobileResourceParent('host-container-terminal'))).toEqual({
      name: 'host-containers', params: { hostId: 'other' }
    })
  })

  it('limits the host chooser to resource list targets', () => {
    expect(mobileHostTarget('other', 'users')).toEqual({
      name: 'host-resources', params: { hostId: 'other' }
    })
  })

  it('scopes the remembered host to the current login and clears it on logout', () => {
    rememberMobileHost('one', 'local')
    expect(readMobileHost('one')).toBe('local')
    expect(readMobileHost('two')).toBeUndefined()
    rememberMobileHost()
    expect(readMobileHost('one')).toBeUndefined()
  })
})
