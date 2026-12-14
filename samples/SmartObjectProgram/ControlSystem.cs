using Crestron.SimplSharp;
using Crestron.SimplSharpPro;
using Crestron.SimplSharpPro.DeviceSupport;
using Crestron.SimplSharpPro.UI;

namespace SmartObjectProgram
{
    /// <summary>
    /// A panel whose widgets are smart objects, as a CH5 contract's are. Smart object 2, on an XPanel at IPID 03 and a
    /// TSW-1070 at IPID 05:
    ///   press d1        toggles the object's feedback d1
    ///   analog a1       echoes to the object's a1 feedback
    ///   serial s1 in    echoes back upper-case on the object's s1
    /// </summary>
    public class ControlSystem : CrestronControlSystem
    {
        private XpanelForHtml5 _xpanel;
        private Tsw1070 _tsw;

        public override void InitializeSystem()
        {
            _xpanel = new XpanelForHtml5(0x03, this);
            _tsw = new Tsw1070(0x05, this);
            foreach (var panel in new BasicTriListWithSmartObject[] { _xpanel, _tsw })
            {
                if (panel.Register() != eDeviceRegistrationUnRegistrationResponse.Success)
                    ErrorLog.Error("Panel {0:X2} failed to register: {1}", panel.ID, panel.RegistrationFailureReason);
                var so = panel.SmartObjects[2];
                so.SigChange += OnSmartObjectSig;
                // Set at start, so the object's joins show on the generated panel (and in list_controls) from the start.
                so.BooleanInput[1].BoolValue = false;
                so.UShortInput[1].UShortValue = 0;
                so.StringInput[1].StringValue = "ready";
            }
        }

        private static void OnSmartObjectSig(GenericBase device, SmartObjectEventArgs args)
        {
            var so = args.SmartObjectArgs;
            switch (args.Event)
            {
                case eSigEvent.BoolChange when args.Sig.Number == 1 && args.Sig.BoolValue:
                    so.BooleanInput[1].BoolValue = !so.BooleanInput[1].BoolValue;
                    break;
                case eSigEvent.UShortChange when args.Sig.Number == 1:
                    so.UShortInput[1].UShortValue = args.Sig.UShortValue;
                    break;
                case eSigEvent.StringChange when args.Sig.Number == 1:
                    so.StringInput[1].StringValue = args.Sig.StringValue.ToUpperInvariant();
                    break;
            }
        }
    }
}
