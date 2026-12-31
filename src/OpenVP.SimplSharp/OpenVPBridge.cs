using System;
using System.Collections.Generic;
using OpenVP.Core;

namespace OpenVP.SimplSharp
{
    /// <summary>
    /// Connects this copy of the API to the slot it runs in. Each program slot loads its own copy
    /// of this assembly into its own load context, so these statics are per slot.
    /// </summary>
    public static class OpenVPBridge
    {
        private static readonly object Gate = new object();
        private static readonly List<IDisposable> Resources = new List<IDisposable>();

        /// <summary>Set by the host right after loading this assembly into a slot.</summary>
        public static ProgramSlot Slot
        {
            get => _slot;
            set
            {
                _slot = value;
                if (value != null && System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(OpenVPBridge).Assembly) != System.Runtime.Loader.AssemblyLoadContext.Default) _last = value;
            }
        }
        private static ProgramSlot _slot;
        // A thread of a program that was stopped may go on; it must not get out then either.
        private static ProgramSlot _last;

        /// <summary>The slot, when its program has to be kept away from real devices now: a throwaway processor, or an automatic test. Else null.</summary>
        internal static ProgramSlot Kept => (_slot ?? _last) is { } s && (s.Processor.Isolated || s.Io.Redirects.Fence.IsUp) ? s : null;

        /// <summary>The control system instance created from the program.</summary>
        public static Crestron.SimplSharpPro.CrestronControlSystem ControlSystem { get; internal set; }

        [ThreadStatic] internal static Action<string> ConsoleSink;

        internal static ProgramSlot RequireSlot =>
            Slot ?? throw new InvalidOperationException("This SIMPL# API only works inside an OpenVP program slot.");

        /// <summary>
        /// Where library callbacks (CTimer, socket and device events) run. Unset: the slot's own thread, which
        /// is right for a SIMPL# Pro program, whose code all runs there. A compiled SIMPL Windows program sets
        /// its own: there the slot thread runs the logic engine, which the step debugger holds at every pause,
        /// and the SIMPL+ modules calling these libraries must keep running while it does.
        /// </summary>
        public static SlotDispatcher Callbacks { get; set; }

        internal static void Post(Action action, string label = null)
        {
            var target = Callbacks ?? Slot?.Dispatcher;
            if (target == null) { action(); return; }
            target.Post(action, label);
        }

        /// <summary>Allocation-free variant: pass a static lambda and what it needs.</summary>
        /// <param name="label">What this event is, for the metrics page: a string, or the user delegate behind it.</param>
        internal static void Post(Action<object?, object?, int> action, object? a, object? b, int i, object label = null)
        {
            var target = Callbacks ?? Slot?.Dispatcher;
            if (target == null) { action(a, b, i); return; }
            target.Post(action, a, b, i, label);
        }

        internal static void Log(string level, string message) => Slot?.Log(level, message);

        /// <summary>A line the program wrote itself (CrestronConsole, ErrorLog): the log shows it as written, without OpenVP's links.</summary>
        internal static void ProgramLog(string level, string message) => Slot?.Log(level, message, fromProgram: true);

        /// <summary>Where a connection to host:port should really go: the slot's network redirects (a program connecting to a
        /// device's address can be sent to a simulator) are applied here. Unchanged when there is none.</summary>
        internal static RedirectResult Redirect(string host, int port, string protocol = "tcp")
        {
            var io = (Slot ?? Kept)?.Io;
            if (io == null || string.IsNullOrEmpty(host)) return new RedirectResult(host, port, null);
            var r = io.Redirects.Resolve(host, port, protocol);
            if (r.Redirected) Log("Info", $"Network redirect: {host}:{port} goes to {r.Host}:{r.Port}" + (string.IsNullOrWhiteSpace(r.Entry?.Note) ? "" : $" ({r.Entry!.Note})"));
            return r;
        }

        /// <summary>The slot is in a throwaway processor, which reaches only simulators.</summary>
        internal static bool Isolated => (_slot ?? _last)?.Processor.Isolated == true;

        /// <summary><see cref="SlotIo.Reach"/>, for connections that redirects don't apply to.</summary>
        internal static (string Host, int Port) Reach(string host, int port) => (Slot ?? Kept)?.Io.Reach(host, port) ?? (host, port);

        /// <summary><see cref="SlotIo.Listen"/>, on every address.</summary>
        internal static System.Net.IPEndPoint Listen(int port) => (Slot ?? Kept)?.Io.Listen(System.Net.IPAddress.Any, port) ?? new System.Net.IPEndPoint(System.Net.IPAddress.Any, port);

        /// <summary>For a connection redirects don't apply to: throws when a test keeps the slot away from real devices.</summary>
        internal static void Fenced(string host, int port)
        {
            if ((Slot ?? Kept)?.Io.Redirects.Fence.Refuse(host, port) is { } why) throw new System.IO.IOException(why);
        }

        /// <summary>List a socket the program opened, for the socket sniffer (null outside a slot).</summary>
        internal static SocketRecord Sock(string kind, string role, string protocol, string local, string remote) =>
            Slot?.Io.Sockets.Open(kind, role, protocol, local, remote);

        internal static string Ep(System.Net.EndPoint ep) => ep is System.Net.IPEndPoint i ? $"{(i.Address.IsIPv4MappedToIPv6 ? i.Address.MapToIPv4() : i.Address)}:{i.Port}" : ep?.ToString() ?? "";

        internal static void Track(IDisposable resource)
        {
            lock (Gate) Resources.Add(resource);
        }

        internal static void Untrack(IDisposable resource)
        {
            lock (Gate) Resources.Remove(resource);
        }

        /// <summary>Called by the host when the slot stops: tell the program, then release timers and sockets.</summary>
        public static void Shutdown()
        {
            try { Crestron.SimplSharp.CrestronEnvironment.Raise(Crestron.SimplSharp.eProgramStatusEventType.Stopping); }
            catch (Exception e) { Log("Error", "Program's Stopping handler threw: " + e.Message); }

            IDisposable[] items;
            lock (Gate) { items = Resources.ToArray(); Resources.Clear(); }
            foreach (var r in items)
            {
                try { r.Dispose(); } catch { /* best effort */ }
            }
        }
    }
}
