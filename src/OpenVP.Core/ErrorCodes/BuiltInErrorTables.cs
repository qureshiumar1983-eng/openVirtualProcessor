using OpenVP.Core.Alerts;

namespace OpenVP.Core.ErrorCodes;

/// <summary>
/// The tables that come with OpenVP: PJLink class 1, a public standard many projectors speak (checked against JBMIA's "PJLink Specifications"
/// version 1.04 of 2013-12-10, sections 2.3, 4.7 and 5.1), and OpenVP's own made-up simulators. There are
/// none for a manufacturer's own protocol: those codes have to come from the device's manual.
/// </summary>
public static class BuiltInErrorTables
{
    public const string PjLink = "pjlink-class1", Simulators = "generic-simulators";

    public static IReadOnlyList<ErrorTable> All { get; } = [MakePjLink(), MakeSimulators()];

    private static ErrorTable MakePjLink()
    {
        var rules = new List<ErrorRule>();
        // %1ERST=fan lamp temperature cover filter other: 0 no error (or the projector has no way to detect it), 1 warning, 2 error.
        void Status(int digit, string code, string warnTitle, string errorTitle, string what, FaultAudience who, string warnDo, string errorDo)
        {
            string Reply(string value) => $"^%1ERST=[012]{{{digit}}}{value}[012]{{{5 - digit}}}$";
            foreach (var (value, title, action, severity) in new[] { ("1", warnTitle, warnDo, AlertSeverity.Warning), ("2", errorTitle, errorDo, AlertSeverity.Critical) })
                rules.Add(new ErrorRule
                {
                    Code = $"ERST {code} {value}", Match = Reply(value), Regex = true, IgnoreCase = true, Title = title, Action = action, Audience = who, Severity = severity,
                    Meaning = $"The projector reports {(value == "1" ? "a warning" : "an error")} for {what}.", ClearedBy = [new ErrorReply { Match = Reply(value == "1" ? "[02]" : "[01]"), Regex = true, IgnoreCase = true }]
                });
        }
        const string service = "If it stays, turn the projector off and have it serviced.";
        Status(0, "fan", "Fan warning", "Fan fault", "its fan", FaultAudience.Technician, "Check the fans and the air vents.", "Turn the projector off, then check the fans and the air vents.");
        Status(1, "lamp", "Lamp warning", "Lamp fault", "its lamp or light source", FaultAudience.Technician, "Check the lamp hours and plan a new lamp.", "Check the lamp or light source and replace it if the projector's manual says so.");
        Status(2, "temperature", "Projector getting too hot", "Projector too hot", "its temperature", FaultAudience.User, "Make sure nothing blocks the air vents.", $"Make sure nothing blocks the air vents and let it cool down. {service}");
        Status(3, "cover", "Cover warning", "Cover open", "its cover", FaultAudience.Technician, "Check that the projector's covers are closed.", "Close the projector's covers.");
        Status(4, "filter", "Filter needs attention", "Filter fault", "its filter", FaultAudience.Technician, "Clean the filter, or replace it.", "Clean the filter, or replace it.");
        Status(5, "other", "Projector warning", "Projector fault", "something other than fan, lamp, temperature, cover or filter", FaultAudience.Technician, "Look at the projector's own menu or status lights.", $"Look at the projector's own menu or status lights. {service}");

        void Error(string code, string title, string meaning, string action, AlertSeverity severity) => rules.Add(new ErrorRule
        {
            Code = code + " {1}", Match = $"^%1([A-Z0-9]{{4}})={code}$", Regex = true, IgnoreCase = true, Title = title, Meaning = meaning, Action = action, Audience = FaultAudience.Technician, Severity = severity,
            ClearedBy = [new ErrorReply { Match = $"^%1([A-Z0-9]{{4}})=(?!{code}$)", Regex = true, IgnoreCase = true }]
        });
        Error("ERR1", "Projector doesn't know the {1} command", "The projector answered “undefined command”: it doesn't have this one. A projector without a lamp answers LAMP this way.", "Check which PJLink commands the projector supports, and what the program sends.", AlertSeverity.Info);
        Error("ERR2", "Projector refused the value sent with {1}", "The projector answered “out of parameter”: it has no such input, setting or mute.", "Check the value the program sends, for example the input number.", AlertSeverity.Info);
        Error("ERR3", "Projector can't do {1} right now", "The projector answered “unavailable time”. That is normal in standby, while the lamp starts and while it switches inputs.", "Wait until it is on and warmed up. If it goes on, check when the program sends the command.", AlertSeverity.Info);
        Error("ERR4", "Projector reports a failure ({1})", "The projector answered “projector/display failure”, so it couldn't do what was asked.", "Look at the projector's own menu or status lights, and at its PJLink error status (ERST).", AlertSeverity.Critical);
        rules.Add(new ErrorRule
        {
            Code = "ERRA", Match = "PJLINK ERRA", IgnoreCase = true, Title = "Projector refused the PJLink password", Meaning = "The password the program uses isn't the projector's.",
            Action = "Set the same PJLink password in the projector and in the program.", Audience = FaultAudience.Technician, Severity = AlertSeverity.Warning,
            ClearedBy = [new ErrorReply { Match = "^%1[A-Z0-9]{4}=", Regex = true, IgnoreCase = true }] // it answers commands again
        });
        return ErrorTableFormat.Clean(new ErrorTable
        {
            Id = PjLink, Name = "PJLink class 1", DeviceKind = "projector", Notes = "The error replies of PJLink class 1, from JBMIA's PJLink Specifications version 1.04 (2013-12-10). The status digits only show when the program asks for them (%1ERST ?).",
            Terminators = ["\\r"], Rules = rules
        });
    }

    private static ErrorTable MakeSimulators() => ErrorTableFormat.Clean(new ErrorTable
    {
        Id = Simulators, Name = "OpenVP's generic simulators", DeviceKind = "simulator", Notes = "For the made-up protocols of the simulators that come with OpenVP, not for a real device.",
        Terminators = ["\\r"],
        Rules =
        [
            new ErrorRule
            {
                Code = "ERR", Match = "ERR", IgnoreCase = true, Title = "Command not understood", Meaning = "The simulator has no rule for what the program sent.",
                Action = "Compare what the program sends with the simulator's rules.", Audience = FaultAudience.Technician, Severity = AlertSeverity.Info
            }
        ]
    });
}
