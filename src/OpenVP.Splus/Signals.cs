using System;
using System.Collections.Generic;
using OpenVP.Core;

namespace Amib.Threading.Internal
{
    /// <summary>Event handler delegate SIMPL+ modules pass for input changes, socket events and so on.</summary>
    public delegate object SmartThreadSPLUSGLobalEventHandler(object args);
}

namespace Crestron.Logos.SplusObjects
{
    using Amib.Threading.Internal;

    public partial class SplusExecutionContext
    {
        public int SourceCodeLine { get; set; }
        internal SplusExecutionContext Outer;
    }

    /// <summary>Passed to an event handler: which input changed.</summary>
    public partial class SignalEventArgs : EventArgs
    {
        public SignalEventArgs(object source, uint id, uint arrayStart)
        {
            Source = source;
            Id = id;
            ArrayStart = arrayStart;
        }

        public object Source { get; }
        public uint Id { get; }
        public uint ArrayStart { get; }

        /// <summary>1-based index within an input array (0 if not in an array).</summary>
        public ushort ArrayIndex => ArrayStart == uint.MaxValue ? (ushort)0 : (ushort)(Id - ArrayStart + 1);
    }

    public partial class InputChangeHandlerWrapper
    {
        public InputChangeHandlerWrapper(SmartThreadSPLUSGLobalEventHandler handler, bool flag)
        {
            Handler = handler;
            Flag = flag;
        }

        public SmartThreadSPLUSGLobalEventHandler Handler { get; }
        public bool Flag { get; }
    }

    public partial class SocketHandlerWrapper : InputChangeHandlerWrapper
    {
        public SocketHandlerWrapper(SmartThreadSPLUSGLobalEventHandler handler, bool flag) : base(handler, flag) { }
    }

    /// <summary>
    /// Handler lists are public <c>List&lt;T&gt;</c> fields because compiled modules call <c>Add</c> on them,
    /// so they can't change type. Firing an event needs a stable copy; this keeps one per list and only
    /// copies again when the list no longer matches it (they are filled once, in the module's initializer).
    /// </summary>
    internal static class HandlerSnapshot
    {
        public static T[] Of<T>(List<T> list, ref T[] cache) where T : class
        {
            var c = cache;
            if (c != null && c.Length == list.Count)
            {
                var same = true;
                for (int i = 0; i < c.Length; i++)
                    if (!ReferenceEquals(c[i], list[i])) { same = false; break; }
                if (same) return c;
            }
            return cache = list.ToArray();
        }
    }

    /// <summary>DIGITAL_INPUT. Value is 1 or 0. PUSH, RELEASE and CHANGE handlers live in these lists.</summary>
    public partial class DigitalInput
    {
        public DigitalInput(uint id, SplusObject owner) : this(id, uint.MaxValue, owner) { }

        public DigitalInput(uint id, uint arrayStart, SplusObject owner)
        {
            Id = id;
            ArrayStart = arrayStart;
            Owner = owner;
        }

        public uint Id { get; }
        public uint ArrayStart { get; }
        public SplusObject Owner { get; }

        public List<InputChangeHandlerWrapper> OnDigitalPush = new List<InputChangeHandlerWrapper>();
        public List<InputChangeHandlerWrapper> OnDigitalRelease = new List<InputChangeHandlerWrapper>();
        public List<InputChangeHandlerWrapper> OnDigitalChange = new List<InputChangeHandlerWrapper>();
        internal InputChangeHandlerWrapper[] PushSnap, ReleaseSnap, ChangeSnap;

        internal int RawValue;
        public int Value => RawValue;
    }

    /// <summary>ANALOG_INPUT.</summary>
    public partial class AnalogInput
    {
        public AnalogInput(uint id, SplusObject owner) : this(id, uint.MaxValue, owner) { }

        public AnalogInput(uint id, uint arrayStart, SplusObject owner)
        {
            Id = id;
            ArrayStart = arrayStart;
            Owner = owner;
        }

        public uint Id { get; }
        public uint ArrayStart { get; }
        public SplusObject Owner { get; }

        public List<InputChangeHandlerWrapper> OnAnalogChange = new List<InputChangeHandlerWrapper>();
        internal InputChangeHandlerWrapper[] ChangeSnap;

        internal ushort RawValue;
        public ushort UshortValue => RawValue;
        public short ShortValue => unchecked((short)RawValue);
        public int IntValue => RawValue;
        public ushort Value => RawValue;
    }

    /// <summary>DIGITAL_OUTPUT.</summary>
    public partial class DigitalOutput
    {
        private int _value;

        public DigitalOutput(uint id, SplusObject owner) : this(id, uint.MaxValue, owner) { }
        public DigitalOutput(uint id, uint arrayStart, SplusObject owner) { Id = id; Owner = owner; }

        public uint Id { get; }
        public SplusObject Owner { get; }

        public int Value
        {
            get => _value;
            set
            {
                _value = value != 0 ? 1 : 0;
                Owner?.EmitOutput(SigKind.Digital, Id, _value != 0);
            }
        }
    }

    /// <summary>ANALOG_OUTPUT.</summary>
    public partial class AnalogOutput
    {
        private ushort _value;

        public AnalogOutput(uint id, SplusObject owner) : this(id, uint.MaxValue, owner) { }
        public AnalogOutput(uint id, uint arrayStart, SplusObject owner) { Id = id; Owner = owner; }

        public uint Id { get; }
        public SplusObject Owner { get; }

        public ushort Value
        {
            get => _value;
            set
            {
                _value = value;
                Owner?.EmitOutput(SigKind.Analog, Id, value);
            }
        }
    }

    /// <summary>Input/output arrays. SIMPL+ arrays are 1-based; index 0 is unused.</summary>
    public partial class InOutArray<T>
    {
        private readonly T[] _items;

        public InOutArray(uint size, SplusObject owner)
        {
            _items = new T[size + 1];
            Owner = owner;
        }

        public SplusObject Owner { get; }
        public int Count => _items.Length - 1;

        public T this[int index]
        {
            get => index >= 0 && index < _items.Length ? _items[index] : default;
            set { if (index >= 0 && index < _items.Length) _items[index] = value; }
        }

        public T this[uint index]
        {
            get => this[(int)index];
            set => this[(int)index] = value;
        }
    }

    /// <summary>Marker for parameter objects (values come from SIMPL Windows).</summary>
    public interface ISplusParameter
    {
        void Set(object value);
    }

    public partial class UShortParameter : ISplusParameter
    {
        public UShortParameter(uint id, SplusObject owner) : this(id, uint.MaxValue, owner) { }
        public UShortParameter(uint id, uint arrayStart, SplusObject owner) { Id = id; }
        public uint Id { get; }
        public ushort Value { get; private set; }
        void ISplusParameter.Set(object v) => Value = (ushort)Math.Clamp(Convert.ToInt64(v ?? 0), 0, 65535);
    }

    public partial class ShortParameter : ISplusParameter
    {
        public ShortParameter(uint id, SplusObject owner) : this(id, uint.MaxValue, owner) { }
        public ShortParameter(uint id, uint arrayStart, SplusObject owner) { Id = id; }
        public uint Id { get; }
        public short Value { get; private set; }
        void ISplusParameter.Set(object v) => Value = unchecked((short)Convert.ToInt64(v ?? 0));
    }

    public partial class UIntParameter : ISplusParameter
    {
        public UIntParameter(uint id, SplusObject owner) : this(id, uint.MaxValue, owner) { }
        public UIntParameter(uint id, uint arrayStart, SplusObject owner) { Id = id; }
        public uint Id { get; }
        public uint Value { get; private set; }
        void ISplusParameter.Set(object v) => Value = unchecked((uint)Convert.ToInt64(v ?? 0));
    }

    public partial class IntParameter : ISplusParameter
    {
        public IntParameter(uint id, SplusObject owner) : this(id, uint.MaxValue, owner) { }
        public IntParameter(uint id, uint arrayStart, SplusObject owner) { Id = id; }
        public uint Id { get; }
        public int Value { get; private set; }
        void ISplusParameter.Set(object v) => Value = unchecked((int)Convert.ToInt64(v ?? 0));
    }

    [AttributeUsage(AttributeTargets.All, AllowMultiple = true)]
    public partial class SplusStructAttribute : Attribute
    {
        public SplusStructAttribute(int order, bool a, bool b) { Order = order; }
        public int Order { get; }
    }

    /// <summary>Base of SIMPL+ STRUCTUREs, including the module's non-volatile variables.</summary>
    public partial class SplusStructureBase
    {
        public SplusStructureBase(SplusObject owner) : this(owner, false) { }
        public SplusStructureBase(SplusObject owner, bool flag) { Owner = owner; }
        public SplusObject Owner;
        public uint PopulateCustomAttributeList(bool flag) => 0;
    }

    /// <summary>A pending WAIT. Can be paused, resumed, retimed and cancelled (PAUSEWAIT, RESUMEWAIT, …).</summary>
    public partial class Wait
    {
        internal Wait(SplusObject owner, string name) { Owner = owner; Name = name; }
        public SplusObject Owner { get; }
        public string Name { get; }
        public string WaitName => Name;
        internal SplusObject.WaitFunction Callback;
        /// <summary>The pending timer: a System.Threading.Timer, or a ClockTimer on the slot's clock (see <see cref="SlotClock"/>).</summary>
        internal IDisposable Timer;
        internal readonly System.Threading.ManualResetEventSlim Done = new System.Threading.ManualResetEventSlim(false);
        private long _due;
        private long _remainingMs = -1;

        private SlotClock Clock => Owner?.Slot?.Clock;
        private long NowMs => Clock is { } c ? (long)c.NowMs() : Environment.TickCount64;

        internal void Start(int ticks)
        {
            Timer?.Dispose();
            var ms = Math.Max(0, ticks) * 10L;
            _due = NowMs + ms;
            _remainingMs = -1;
            if (Clock is { } clock)
            {
                var t = clock.CreateTimer(() => Owner.RunWait(this));
                Timer = t;
                t.Change(ms, System.Threading.Timeout.Infinite);
            }
            else Timer = new System.Threading.Timer(_ => Owner.RunWait(this), null, ms, System.Threading.Timeout.Infinite);
        }

        public void RemoveFromList() => Owner?.RemoveWait(this);
        public void Cancel() => Owner?.RemoveWait(this);
        public void Pause()
        {
            if (_remainingMs >= 0) return;
            Timer?.Dispose();
            _remainingMs = Math.Max(0, _due - NowMs);
        }
        public void Resume()
        {
            if (_remainingMs < 0) return;
            Start((int)(_remainingMs / 10));
        }
        public void Retime(int ticks) => Start(ticks);
    }

    public partial class SimplPlusException : Exception
    {
        public SimplPlusException(Exception inner, SplusObject owner) : base(inner?.Message, inner) { }
    }

    /// <summary>File search result for FindFirst/FindNext.</summary>
    public partial struct FILE_INFO
    {
        public CrestronString Name;
        public ushort iAttributes;
        public ushort iTime;
        public ushort iDate;
        public uint lSize;
        internal DateTime Modified;

        public void PopulateDefaults()
        {
            Name = new CrestronString("");
            iAttributes = 0; iTime = 0; iDate = 0; lSize = 0;
        }
    }
}
