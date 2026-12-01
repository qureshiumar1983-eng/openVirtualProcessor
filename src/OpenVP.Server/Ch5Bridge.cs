using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenVP.Server;

/// <summary>
/// For a CH5 project that carries Crestron's WebXPanel library. That library connects to the processor by itself:
/// it fetches a token from https://HOST/cws/websocket/getWebSocketToken and opens wss://HOST:49200 from a worker,
/// with the IP ID written in the project. In a browser both fail against OpenVP's self-signed certificate, and the
/// IP ID is the project's, not the one the page was opened for. So the page gets this small script before its own:
/// the token request is answered in the page, and a WebSocket to another host (in the page or in a worker started
/// from a blob) is opened to OpenVP's own address instead, where the same CIP is spoken for the slot and IP ID
/// the page was opened for. The project's own CrComLib and components are left alone.
/// </summary>
public static class Ch5Bridge
{
    /// <summary>The script tag to put first in a project page. <paramref name="cipPath"/> is the WebSocket path on this server.</summary>
    public static string Snippet(string cipPath) =>
        "<script>(" + Script + ")(" + JsonSerializer.Serialize(cipPath) + "," + JsonSerializer.Serialize(Token()) + ");</script>";

    /// <summary>Shaped like the token a processor hands out. It grants nothing and is never checked.</summary>
    private static string Token()
    {
        static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return B64("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"u8.ToArray()) + "."
            + B64(Encoding.ASCII.GetBytes($"{{\"iss\":\"OpenVP\",\"iat\":{now},\"exp\":{now + 86400}}}")) + "."
            + B64(RandomNumberGenerator.GetBytes(32));
    }

    private const string Script = """
function (path, token) {
  var target = (location.protocol === "https:" ? "wss://" : "ws://") + location.host + path;
  window.OPENVP_CH5_BRIDGE = { url: target };

  // The token: answered here, nothing is asked of port 443.
  var realFetch = window.fetch;
  if (realFetch) window.fetch = function (input) {
    var u = typeof input === "string" ? input : (input && input.url) || String(input);
    if (/\/cws\/websocket\/getWebSocketToken/i.test(u))
      return Promise.resolve(new Response(token, { status: 200, headers: { "Content-Type": "text/plain" } }));
    return realFetch.apply(this, arguments);
  };

  // A WebSocket to another host is the processor connection: open it to OpenVP instead.
  function patchWebSocket(g, T, H) {
    var W = g.WebSocket;
    if (!W || W.__openvp) return;
    function S(u, p) {
      var h = "";
      try { h = new URL(String(u)).host; } catch (e) { }
      if (h && h !== H) return new W(T);
      return p === undefined ? new W(u) : new W(u, p);
    }
    S.prototype = W.prototype;
    S.CONNECTING = 0; S.OPEN = 1; S.CLOSING = 2; S.CLOSED = 3;
    S.__openvp = true;
    g.WebSocket = S;
  }
  patchWebSocket(window, target, location.host);

  // The library opens its socket in a worker made from a blob: the same patch goes in front of the worker's code.
  var RealWorker = window.Worker;
  if (RealWorker) {
    var W2 = function (url, opts) {
      var s = String(url);
      if (/^blob:/i.test(s) && !(opts && opts.type === "module")) {
        try {
          var src = "(" + patchWebSocket.toString() + ")(self," + JSON.stringify(target) + "," + JSON.stringify(location.host) + ");"
            + "importScripts(" + JSON.stringify(s) + ");";
          var wrapped = URL.createObjectURL(new Blob([src], { type: "text/javascript" }));
          return opts === undefined ? new RealWorker(wrapped) : new RealWorker(wrapped, opts);
        } catch (e) { }
      }
      return opts === undefined ? new RealWorker(url) : new RealWorker(url, opts);
    };
    W2.prototype = RealWorker.prototype;
    window.Worker = W2;
  }
}
""";
}
