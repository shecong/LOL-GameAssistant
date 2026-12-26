// 同时支持 H5 和 App 的 SocketTask。只使用 SignalR 的 WebSockets + JSON 文本子集。
// 地址中不携带配对码或设备凭据，配对和鉴权在握手成功后通过 Hub 方法完成。
export function serverBase(value) {
  if (typeof value !== 'string' || value.length > 256) return ''
  const parts = value.trim().replace(/\/+$/, '').match(/^(https?):\/\/([a-z0-9.-]+|\[[a-f0-9:]+\])(?::(\d{1,5}))?((?:\/[a-z0-9._~-]+)*)$/i)
  if (!parts) return ''
  const [, protocol, host, port, path] = parts
  if (protocol.toLowerCase() !== 'https' && !['localhost', '127.0.0.1', '[::1]'].includes(host.toLowerCase())) return ''
  if ((port && (+port === 0 || +port > 65535)) || path.split('/').some(p => p === '.' || p === '..')) return ''
  return protocol.toLowerCase() + '://' + host.toLowerCase() + (port ? ':' + port : '') + path
}

const separator = '\x1e'
const handshakeMs = 12000
const invocationMs = 12000

export function openCompanionSocket(server, handlers) {
  const base = serverBase(server)
  if (!base) throw new Error('服务器地址无效')
  let task
  let closed = false
  let ready = false
  let buffer = ''
  let id = 0
  let lastSent = 0
  let lastReceived = Date.now()
  const pending = new Map()

  function finish(notify = true) {
    if (closed) return
    closed = true
    clearInterval(heartbeat)
    for (const request of pending.values()) {
      clearTimeout(request.timeout)
      request.reject(new Error('连接中断'))
    }
    pending.clear()
    try { task?.close({ code: 1000, complete() {} }) } catch { /* 已关闭 */ }
    if (notify) handlers.disconnected()
  }

  function send(message) {
    if (closed) return
    lastSent = Date.now()
    try {
      task.send({ data: JSON.stringify(message) + separator, fail: () => finish() })
    } catch { finish() }
  }

  function invoke(target, ...args) {
    if (closed || !ready) return Promise.reject(new Error('连接未就绪'))
    return new Promise((resolve, reject) => {
      const invocationId = String(++id)
      const timeout = setTimeout(() => finish(), invocationMs)
      pending.set(invocationId, { resolve, reject, timeout })
      send({ type: 1, invocationId, target, arguments: args })
    })
  }

  function receive(data) {
    if (closed) return
    if (typeof data !== 'string' || buffer.length + data.length > 65536) return finish()
    const parts = (buffer + data).split(separator)
    buffer = parts.pop()
    for (const text of parts) {
      if (closed) return
      const message = JSON.parse(text)
      lastReceived = Date.now()
      if (!ready) {
        if (!message || message.error || message.type || Array.isArray(message) || typeof message !== 'object') return finish()
        ready = true
        handlers.connected()
      } else if (message.type === 1) {
        handlers.event(message.target, ...message.arguments)
      } else if (message.type === 3) {
        const request = pending.get(message.invocationId)
        if (!request) continue
        clearTimeout(request.timeout)
        pending.delete(message.invocationId)
        if (message.error) request.reject(new Error('服务器拒绝请求'))
        else request.resolve(message.result)
      } else if (message.type !== 6) {
        // Close 和本协议未使用的传输类型均终止本次连接。
        return finish()
      }
    }
  }

  const heartbeat = setInterval(() => {
    const now = Date.now()
    if (now - lastReceived >= (ready ? 45000 : handshakeMs)) return finish()
    if (ready && now - lastSent >= 12000) send({ type: 6 })
  }, 1000)
  try {
    task = uni.connectSocket({
      url: base.replace(/^http/, 'ws') + '/hubs/companion',
      sslVerify: true,
      // 传入回调才会直接返回 SocketTask。
      success() {},
      fail() { Promise.resolve().then(() => finish()) }
    })
    task.onOpen(() => send({ protocol: 'json', version: 1 }))
    task.onError(() => finish())
    task.onClose(() => finish())
    task.onMessage(({ data }) => {
      try { receive(data) } catch { finish() }
    })
  } catch {
    finish(false)
    throw new Error('无法建立连接')
  }
  return { invoke, close: () => finish(false) }
}
