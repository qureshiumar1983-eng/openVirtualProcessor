using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace SystemCallsProbe
{
    /// <summary>Calls the way processor programs make them, with processor paths and device addresses.</summary>
    public static class Probe
    {
        public static string WriteThenRead(string text)
        {
            Directory.CreateDirectory("/user/probe");
            File.WriteAllText("/user/probe/a.txt", text);
            using (var r = new StreamReader("\\USER\\probe\\a.txt")) return r.ReadToEnd();
        }

        public static bool Exists(string path) => File.Exists(path);

        public static string[] List(string folder) => Directory.GetFiles(folder);

        public static string[] ListLinq(string folder) => System.Linq.Enumerable.ToArray(Directory.EnumerateFiles(folder, "*.txt"));

        public static string CurrentDirectory() => Directory.GetCurrentDirectory();

        /// <summary>A path relative to the program, as a processor resolves it: in the program's own folder.</summary>
        public static string WriteRelative(string name, string text)
        {
            File.WriteAllText(name, text);
            return File.ReadAllText(Directory.GetCurrentDirectory() + "/" + name);
        }

        /// <summary>Load a plugin from bytes, the way programs load drivers they download, and return its location and a type.</summary>
        public static object LoadPlugin(byte[] dll, string type) => System.Reflection.Assembly.Load(dll).GetType(type, true);

        public static string XmlRoundTrip()
        {
            new XDocument(new XElement("room", new XAttribute("name", "Boardroom"))).Save("/nvram/room.xml");
            return XDocument.Load("/nvram/room.xml").Root.Attribute("name").Value;
        }

        public static string FileInfoCopy()
        {
            File.WriteAllText("/user/src.txt", "copied");
            new FileInfo("/user/src.txt").CopyTo("/user/dst.txt", true);
            return File.ReadAllText("/user/dst.txt");
        }

        public static string TcpHello(string host, int port)
        {
            using (var c = new TcpClient())
            {
                c.Connect(host, port);
                var buf = new byte[64];
                var n = c.GetStream().Read(buf, 0, buf.Length);
                return Encoding.ASCII.GetString(buf, 0, n);
            }
        }

        public static string TcpCtorHello(string host, int port)
        {
            using (var c = new TcpClient(host, port))
            {
                var buf = new byte[64];
                var n = c.GetStream().Read(buf, 0, buf.Length);
                return Encoding.ASCII.GetString(buf, 0, n);
            }
        }

        public static string SocketHello(string address, int port)
        {
            using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                s.Connect(new IPEndPoint(IPAddress.Parse(address), port));
                var buf = new byte[64];
                var n = s.Receive(buf);
                return Encoding.ASCII.GetString(buf, 0, n);
            }
        }

        public static void UdpSend(string host, int port, string message)
        {
            using (var u = new UdpClient())
            {
                var b = Encoding.ASCII.GetBytes(message);
                u.Send(b, b.Length, host, port);
            }
        }

        public static string HttpGet(string url)
        {
            using (var h = new HttpClient()) return h.GetStringAsync(url).Result;
        }

        // .NET Framework APIs that .NET 8 doesn't have: never called by the tests, only scanned.
        public static void Remoting() => System.Runtime.Remoting.RemotingConfiguration.Configure("app.config", false);

        public static object Wcf() => new System.ServiceModel.BasicHttpBinding();
    }
}
