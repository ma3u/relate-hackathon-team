import Foundation
import HealthGraph
import Network
import NIOCore
import NIOHTTP1
import NIOTransportServices

/// HTTPS server for `ReceiverCore` on SwiftNIO over Apple's Network framework:
/// TLS is the operating system's, nothing is bundled. Non-blocking: a client
/// that stalls (no TLS hello, a slow upload) never holds up the others; idle
/// connections are closed after 60 s. Only devices on the home network get a
/// connection, and only so many at once (`ConnectionLimit`).
public final class ReceiverServer {
  let core: ReceiverCore
  let tls: TLSIdentity
  /// Counted from the TLS handshake on: Apple's TLS hands a connection over only once it is done.
  public let limit = ConnectionLimit()
  let group = NIOTSEventLoopGroup(loopCount: 2)
  var channel: Channel?

  public init(core: ReceiverCore, identity: Identity) throws {
    self.core = core
    tls = try TLSIdentity(identity)
  }

  /// Binds and returns the port (pass 0 for any free port).
  @discardableResult
  public func start(host: String = "0.0.0.0", port: Int) throws -> Int {
    let core = self.core
    let limit = self.limit
    let options = NWProtocolTLS.Options()
    let sec = options.securityProtocolOptions
    sec_protocol_options_set_local_identity(sec, tls.secIdentity)
    sec_protocol_options_set_min_tls_protocol_version(sec, .TLSv12)
    let bootstrap = NIOTSListenerBootstrap(group: group)
      .serverChannelOption(ChannelOptions.socketOption(.so_reuseaddr), value: 1)
      .tlsOptions(options)
      .childChannelInitializer { channel in
        channel.eventLoop.makeCompletedFuture {
          try channel.pipeline.syncOperations.addHandler(Admission(limit))
          try ReceiverServer.configureHTTP(channel, core: core)
        }
      }
    let channel = try bootstrap.bind(host: host, port: port).wait()
    self.channel = channel
    return channel.localAddress?.port ?? port
  }

  public func wait() throws { try channel?.closeFuture.wait() }

  public func stop() {
    try? channel?.close().wait()
    try? group.syncShutdownGracefully()
    tls.remove()
  }

  /// Everything after TLS: idle timeout, HTTP/1.1, the receiver. Shared with the
  /// command-line server (`HealthGraphReceiverNIOSSL`).
  package static func configureHTTP(_ channel: Channel, core: ReceiverCore) throws {
    let ops = channel.pipeline.syncOperations
    try ops.addHandler(IdleStateHandler(readTimeout: .seconds(60)))
    try ops.addHandler(CloseOnIdle())
    try ops.configureHTTPServerPipeline(withErrorHandling: true)
    try ops.addHandler(HTTPHandler(core: core))
  }
}

/// How many connections the receiver holds at once, in all and from one address. A device on the
/// same Wi-Fi that opens connections and never finishes a request could otherwise use up the
/// receiver; the iPhone needs a few at a time.
public final class ConnectionLimit: @unchecked Sendable {
  public let total: Int
  public let perAddress: Int
  private let lock = NSLock()
  private var open: [String: Int] = [:]
  private var count = 0

  public init(total: Int = 32, perAddress: Int = 8) {
    self.total = total
    self.perAddress = perAddress
  }

  /// Takes a slot for `address`, or returns false when none is free.
  public func acquire(_ address: String) -> Bool {
    lock.lock()
    defer { lock.unlock() }
    guard count < total, open[address, default: 0] < perAddress else { return false }
    count += 1
    open[address, default: 0] += 1
    return true
  }

  public func release(_ address: String) {
    lock.lock()
    defer { lock.unlock() }
    guard let n = open[address] else { return }
    count -= 1
    open[address] = n > 1 ? n - 1 : nil
  }
}

/// First in the pipeline: closes a connection from outside the home network, or one over the limit,
/// before TLS or HTTP does any work for it.
package final class Admission: ChannelInboundHandler {
  package typealias InboundIn = NIOAny
  let limit: ConnectionLimit
  var address: String?

  package init(_ limit: ConnectionLimit) { self.limit = limit }

  package func channelActive(context: ChannelHandlerContext) {
    let ip = context.channel.remoteAddress?.ipAddress
    guard let ip, Network.isPrivate(ip), limit.acquire(ip) else {
      context.close(promise: nil)
      return
    }
    address = ip
    context.fireChannelActive()
  }

  package func channelInactive(context: ChannelHandlerContext) {
    if let address { limit.release(address) }
    address = nil
    context.fireChannelInactive()
  }
}

final class CloseOnIdle: ChannelInboundHandler {
  typealias InboundIn = NIOAny
  func userInboundEventTriggered(context: ChannelHandlerContext, event: Any) {
    if event is IdleStateHandler.IdleStateEvent { context.close(promise: nil) }
    context.fireUserInboundEventTriggered(event)
  }
}

final class HTTPHandler: ChannelInboundHandler {
  typealias InboundIn = HTTPServerRequestPart
  typealias OutboundOut = HTTPServerResponsePart

  /// The first request's head must arrive within this of connecting; a request's body within
  /// `bodyDeadline` of its head. Later requests on a kept-alive connection have the idle timeout.
  static let headDeadline = TimeAmount.seconds(10)
  static let bodyDeadline = TimeAmount.seconds(120)

  let core: ReceiverCore
  var head: HTTPRequestHead?
  var body = ByteBuffer()
  var tooLarge = false
  /// Set from the head alone (`ReceiverCore.refusal`): the body is thrown away, never held.
  var refused: ReceiverCore.Response?
  var deadline: Scheduled<Void>?

  init(core: ReceiverCore) { self.core = core }

  func channelActive(context: ChannelHandlerContext) {
    arm(context, Self.headDeadline)
    context.fireChannelActive()
  }

  func handlerAdded(context: ChannelHandlerContext) {
    if context.channel.isActive { arm(context, Self.headDeadline) }
  }

  func handlerRemoved(context: ChannelHandlerContext) {
    deadline?.cancel()
    deadline = nil
  }

  /// Closes the connection unless the next step comes within `time`.
  private func arm(_ context: ChannelHandlerContext, _ time: TimeAmount?) {
    deadline?.cancel()
    deadline = time.map { time in
      let channel = context.channel
      return context.eventLoop.scheduleTask(in: time) { channel.close(promise: nil) }
    }
  }

  func channelRead(context: ChannelHandlerContext, data: NIOAny) {
    switch unwrapInboundIn(data) {
    case .head(let h):
      head = h
      body.clear()
      arm(context, Self.bodyDeadline)
      var headers: [String: String] = [:]
      for (name, value) in h.headers { headers[name.lowercased()] = value }
      let ip = context.channel.remoteAddress?.ipAddress
      refused = core.refusal(method: h.method.rawValue, path: h.uri, headers: headers, remoteIP: ip)
      if let refused { core.logRefused(h.method.rawValue, h.uri, ip, refused) }
      tooLarge = (h.headers.first(name: "content-length").flatMap(Int.init) ?? 0) > ReceiverCore.maxWireBody
    case .body(var chunk):
      if refused != nil || tooLarge { return }
      if body.readableBytes + chunk.readableBytes > ReceiverCore.maxWireBody {
        tooLarge = true
        body.clear()
      } else {
        body.writeBuffer(&chunk)
      }
    case .end:
      arm(context, nil)
      guard let head else { return }
      if let refused {
        return respond(context, head, refused, close: true)
      }
      if tooLarge {
        return respond(context, head, ReceiverCore.Response(413, ["error": "a FHIR Bundle up to 10 MB is required"]), close: true)
      }
      var headers: [String: String] = [:]
      for (name, value) in head.headers { headers[name.lowercased()] = value }
      let ip = context.channel.remoteAddress?.ipAddress
      let request = ReceiverCore.Request(
        method: head.method.rawValue, path: head.uri, headers: headers, remoteIP: ip,
        body: Data(body.readableBytesView))
      body.clear()
      let loop = context.eventLoop
      let bound = NIOLoopBound((self, context), eventLoop: loop)
      core.handle(request) { response in
        loop.execute {
          let (handler, context) = bound.value
          handler.respond(context, head, response)
        }
      }
    }
  }

  func respond(_ context: ChannelHandlerContext, _ head: HTTPRequestHead, _ response: ReceiverCore.Response,
    close: Bool = false)
  {
    var headers = HTTPHeaders()
    headers.add(name: "Content-Type", value: response.sealed ? "application/octet-stream" : "application/json")
    if response.sealed { headers.add(name: SealedExchange.headerName, value: "1") }
    headers.add(name: "Content-Length", value: String(response.body.count))
    headers.add(name: "Server", value: "RelateHealthGraph/2 (Swift)")
    let keepAlive = head.isKeepAlive && !close
    if !keepAlive { headers.add(name: "Connection", value: "close") }
    let status = HTTPResponseStatus(statusCode: response.status)
    context.write(wrapOutboundOut(.head(HTTPResponseHead(version: head.version, status: status, headers: headers))), promise: nil)
    context.write(wrapOutboundOut(.body(.byteBuffer(ByteBuffer(bytes: response.body)))), promise: nil)
    let done = context.writeAndFlush(wrapOutboundOut(.end(nil)))
    if !keepAlive { done.whenComplete { _ in context.close(promise: nil) } }
  }
}
