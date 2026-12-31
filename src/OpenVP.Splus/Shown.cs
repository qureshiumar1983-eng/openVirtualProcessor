using System;
using System.Collections.Generic;
using System.Globalization;
using OpenVP.Core;
using OpenVP.Core.Inspection;

namespace Crestron.Logos.SplusObjects
{
    internal interface IShownArray { IReadOnlyList<(string, object)> Items(); }

    public partial class InOutArray<T> : IShownArray
    {
        IReadOnlyList<(string, object)> IShownArray.Items()
        {
            var list = new List<(string, object)>();
            for (var i = 0; i < _items.Length && list.Count < ObjectReader.MaxItems; i++) if (_items[i] != null) list.Add(($"({i})", _items[i]));
            return list;
        }
    }

    public partial class SplusObject
    {
        /// <summary>How a SIMPL+ variable is shown (docs/source-view.md): its value. Only reads what is stored, on any thread.</summary>
        ShownValue ISplusModule.Describe(object value) => value switch
        {
            DigitalInput d => new ShownValue(d.RawValue == 0 ? "0" : "1"),
            AnalogInput a => new ShownValue(a.RawValue.ToString(CultureInfo.InvariantCulture)),
            DigitalOutput d => new ShownValue(d.Value == 0 ? "0" : "1"),
            AnalogOutput a => new ShownValue(a.Value.ToString(CultureInfo.InvariantCulture)),
            CrestronString s => new ShownValue("\"" + SecretText.Show(s.Str ?? "", ObjectReader.MaxText) + "\""),
            UShortParameter p => new ShownValue(p.Value.ToString(CultureInfo.InvariantCulture)),
            ShortParameter p => new ShownValue(p.Value.ToString(CultureInfo.InvariantCulture)),
            UIntParameter p => new ShownValue(p.Value.ToString(CultureInfo.InvariantCulture)),
            IntParameter p => new ShownValue(p.Value.ToString(CultureInfo.InvariantCulture)),
            Wait w => new ShownValue("WAIT " + w.Name),
            IShownArray a => new ShownValue(null, a.Items()),
            SplusObject m => new ShownValue(m == this ? null : "SIMPL+ module " + m.InstanceName),
            SplusStructureBase => null,
            _ => OpenVP.SimplSharp.Shown.Describe(value)
        };
    }
}
