using System.Net;
using System.Net.Sockets;
using OpenVP.Core;
using OpenVP.Panels;

namespace OpenVP.Tests;

/// <summary>
/// Drives <see cref="CipDeviceClient"/> against a tiny fake processor over loopback TCP (the same style as
/// <see cref="CipTests"/>, with the roles reversed: here the test is the processor and OpenVP is the device).
/// </summary>
public static class CipDeviceClientTests
{
    [Test]
    public static void Signs_on_records_commands_and_sends_feedback()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        // Fake processor: accept, send WhoAreYou, read the sign-on, accept it, drive the device a command, read feedback.
        var proc = Task.Run(() =>
        {
            using var conn = listener.AcceptTcpClient();
            var s = conn.GetStream();
            s.ReadTimeout = 4000;

            s.Write(Cip.WhoAreYouPacket());

            var signOn = Read(s);
            // The default client uses the long 0x01 form; the IP ID sits where DecodeConnectIpId finds it.
            var gotIpId = Cip.DecodeConnectIpId(signOn.type, signOn.payload);
            Assert.Equal((uint?)0x11, gotIpId, "processor read our IP ID from the sign-on");

            s.Write(Cip.ConnectOk(0x11));

            // Command the device: set serial join 1 (the kind of join an NVX stream URL would use) and digital 3 high.
            s.Write(Cip.Serial(1, "rtsp://cmd.example/live.sdp"));
            s.Write(Cip.Digital(3, true));

            // Expect the device to answer with a feedback join (analog 2 = 7).
            var feedback = ReadJoin(s, k => k.Kind == SigKind.Analog && k.Join == 2);
            Assert.Equal((object)(ushort)7, feedback, "processor received the analog feedback the device sent");
        });

        var seen = new List<CipDeviceRecord>();
        using var client = new CipDeviceClient("127.0.0.1", port, 0x11, longSignOn: true) { HeartbeatInterval = TimeSpan.Zero };
        client.FrameReceived += r => { lock (seen) seen.Add(r); };

        var result = client.StartAsync().GetAwaiter().GetResult();
        Assert.Equal(Cip.ConnectResult.Accepted, result, "sign-on accepted");
        Assert.True(client.Registered, "registered");

        // The two commands the processor sent must show up as recorded command joins.
        Assert.Eventually(() => client.CommandJoinsSeen.ContainsKey(new JoinKey(SigKind.Serial, 1))
                             && client.CommandJoinsSeen.ContainsKey(new JoinKey(SigKind.Digital, 3)), "both commands recorded");
        Assert.Equal((object)"rtsp://cmd.example/live.sdp", client.CommandJoinsSeen[new JoinKey(SigKind.Serial, 1)], "serial command value");
        Assert.Equal((object)true, client.CommandJoinsSeen[new JoinKey(SigKind.Digital, 3)], "digital command value");

        // Send feedback back; the fake processor asserts it arrives.
        client.SendAnalog(2, 7).GetAwaiter().GetResult();

        proc.GetAwaiter().GetResult();
        Assert.True(seen.Count >= 2, "FrameReceived fired for the commands");
    }

    [Test]
    public static void Logs_unknown_frame_types_for_the_handshake_experiment()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var proc = Task.Run(() =>
        {
            using var conn = listener.AcceptTcpClient();
            var s = conn.GetStream();
            s.ReadTimeout = 4000;
            s.Write(Cip.WhoAreYouPacket());
            Read(s); // sign-on
            s.Write(Cip.ConnectOk(0x11));
            // A frame the panel path never produces: an unknown type 0x42 with some bytes.
            s.Write(Cip.Frame(0x42, 0xDE, 0xAD, 0xBE, 0xEF));
            Thread.Sleep(200);
        });

        var logs = new List<string>();
        using var client = new CipDeviceClient("127.0.0.1", port, 0x11, longSignOn: true, log: m => { lock (logs) logs.Add(m); })
        { HeartbeatInterval = TimeSpan.Zero };
        client.StartAsync().GetAwaiter().GetResult();

        Assert.Eventually(() => client.Records.Any(r => r.FrameType == 0x42 && r.Hex == "DEADBEEF"), "unknown frame recorded raw");
        proc.GetAwaiter().GetResult();
        Assert.True(logs.Any(l => l.Contains("unknown frame type 42")), "unknown frame logged for mapping");
    }

    private static (byte type, byte[] payload) Read(NetworkStream s)
    {
        var h = new byte[3];
        s.ReadExactly(h);
        var payload = new byte[(h[1] << 8) | h[2]];
        s.ReadExactly(payload);
        return (h[0], payload);
    }

    private static object ReadJoin(NetworkStream s, Func<JoinKey, bool> match)
    {
        for (int i = 0; i < 40; i++)
        {
            var (type, payload) = Read(s);
            if (Cip.DecodeJoin(type, payload) is var (k, v) && match(k)) return v;
        }
        throw new AssertException("expected join not received");
    }
}
