namespace OpenVP.Core.Playbooks;

/// <summary>
/// The playbooks that ship with OpenVP. They are about faults every meeting room has and name no maker or model. What they ask of the person in the room is safe
/// for anyone: look, listen, press a button that is meant for it, push in a signal cable within reach. Never open or climb on anything, move equipment or
/// touch mains wiring. Named signals (<see cref="PlaybookNames"/>) are used where a room has them and passed over where it doesn't.
/// </summary>
public static class BuiltInPlaybooks
{
    public static IReadOnlyList<Playbook> All { get; } = Json().Select(Playbook.Parse).ToList();

    private static string[] Json() =>
    [
        """
        {
          "id": "no-picture", "title": "No picture on the display", "version": 1,
          "description": "The room is on but the screen is dark or says there is no signal.",
          "appliesTo": { "symptoms": ["no-picture"], "failedTests": ["*picture*", "*display*", "*projector*"] },
          "steps": [
            { "id": "is-on", "kind": "check", "text": "Checking whether the display is on", "condition": "@display.on=1", "withinSeconds": 3, "onPass": "what-shows", "onFail": "turn-on", "onUnavailable": "what-shows" },
            { "id": "turn-on", "kind": "act", "text": "Turn the display on. It can take half a minute to show a picture.", "do": "press", "control": "@display.power-on", "risk": "low", "approvedFor": ["user", "technician"], "onPass": "came-on", "onFail": "what-shows" },
            { "id": "came-on", "kind": "check", "text": "Waiting for the display to come on", "condition": "@display.on=1", "withinSeconds": 45, "onPass": "ask-fixed-early", "onFail": "what-shows" },
            { "id": "ask-fixed-early", "kind": "ask", "audience": "user", "text": "Is there a picture now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "what-shows" } ], "ifNotAudience": "hand-over" },
            { "id": "what-shows", "kind": "ask", "audience": "user", "text": "What do you see on the screen?", "answers": [
              { "id": "dark", "text": "Nothing at all, it is dark", "next": "power-light" },
              { "id": "no-signal", "text": "A message such as \"no signal\", or a plain colour", "next": "pick-source" },
              { "id": "other", "text": "A picture, but the wrong one", "next": "pick-source" } ], "ifNotAudience": "hand-over" },
            { "id": "power-light", "kind": "say", "audience": "user", "text": "On the touch panel, turn the room off, wait until it says it is off, then turn it on again. Give the display a full minute. Please don't climb up to it or reach behind it.", "next": "ask-after-power" },
            { "id": "ask-after-power", "kind": "ask", "audience": "user", "text": "Is there a picture now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "message", "text": "Not yet, but the screen is lit", "next": "pick-source" }, { "id": "no", "text": "No, still dark", "next": "says-on" } ] },
            { "id": "says-on", "kind": "check", "text": "Checking whether the display reports that it is on", "condition": "@display.on=1", "withinSeconds": 0, "onPass": "tech-lit", "onFail": "tech-power" },
            { "id": "tech-lit", "kind": "ask", "audience": "technician", "text": "The display reports that it is on, but the screen is dark. Press the menu button on the display or its remote. Does its own menu appear?", "answers": [
              { "id": "yes", "text": "Yes", "next": "tech-source" }, { "id": "no", "text": "No", "next": "panel-fault" } ], "ifNotAudience": "hand-over" },
            { "id": "pick-source", "kind": "say", "audience": "user", "text": "On the touch panel, choose what you want to show, even if it already looks chosen. If it is your laptop, check that its cable is pushed in firmly at both ends and that the laptop is awake.", "next": "ask-after-source" },
            { "id": "ask-after-source", "kind": "ask", "audience": "user", "text": "Is there a picture now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "tech-source" } ] },
            { "id": "tech-power", "kind": "ask", "audience": "technician", "text": "Look at the display's power light. What does it show?", "answers": [
              { "id": "off", "text": "No light at all", "next": "no-power" }, { "id": "standby", "text": "Standby", "next": "tech-manual" }, { "id": "on", "text": "On", "next": "tech-source" } ], "ifNotAudience": "hand-over" },
            { "id": "tech-manual", "kind": "say", "audience": "technician", "text": "Turn the display on with its own remote or button. If that works, the display is fine and the control connection isn't: check its network or serial connection and the display's own setting for being controlled in standby.", "next": "tech-result" },
            { "id": "tech-source", "kind": "ask", "audience": "technician", "text": "Check that the right input is chosen on the display itself. Then: is there a computer connected that you can use, the room's own or a laptop? A test picture on it shows which part has the fault.", "answers": [
              { "id": "yes", "text": "Yes", "next": "tp-open" }, { "id": "no", "text": "No", "next": "tech-swap" } ], "ifNotAudience": "hand-over" },
            { "id": "tp-open", "kind": "say", "audience": "technician", "testPicture": true, "text": "Open OpenVP's test picture on that computer. Say on the page which source the computer is, and make it full screen.", "next": "tp-check" },
            { "id": "tp-check", "kind": "check", "text": "Checking whether the test picture is open", "condition": "@test-picture.open=1", "withinSeconds": 15, "onPass": "tp-show", "onFail": "tp-own" },
            { "id": "tp-own", "kind": "ask", "audience": "technician", "text": "OpenVP can't see the test picture; the computer may not be signed in. Does the computer show the colour bars on its own screen?", "answers": [
              { "id": "yes", "text": "Yes", "next": "tp-by-hand" }, { "id": "no-screen", "text": "It has no screen of its own", "next": "tp-by-hand" }, { "id": "no", "text": "No", "next": "tech-swap" } ] },
            { "id": "tp-show", "kind": "act", "text": "Switch the room to the computer with the test picture? It replaces what is on the display.", "do": "show", "risk": "medium", "approvedFor": ["technician"], "onPass": "tp-seen", "onFail": "tp-by-hand" },
            { "id": "tp-by-hand", "kind": "say", "audience": "technician", "text": "On the touch panel, choose the computer with the test picture.", "next": "tp-seen" },
            { "id": "tp-seen", "kind": "ask", "audience": "technician", "text": "Give it a few seconds. What do you see on the display?", "answers": [
              { "id": "bars", "text": "The colour bars", "next": "tp-source" }, { "id": "bad", "text": "The colour bars, but flickering, in wrong colours or with a part missing", "next": "tp-cable" }, { "id": "none", "text": "No colour bars", "next": "tp-still" } ] },
            { "id": "tp-source", "kind": "ask", "audience": "technician", "text": "So the display works, and so does the way to it from that computer. Now choose what should be shown. Is there a picture?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "source-fault" } ] },
            { "id": "tp-still", "kind": "check", "text": "Checking whether the computer still shows the test picture", "condition": "@test-picture.open=1", "withinSeconds": 0, "onPass": "tp-display", "onFail": "tp-awake" },
            { "id": "tp-awake", "kind": "ask", "audience": "technician", "text": "Is the computer still awake, with the test picture in front?", "answers": [
              { "id": "yes", "text": "Yes, or I can't tell", "next": "tp-display" }, { "id": "no", "text": "No", "next": "tp-open" } ] },
            { "id": "tp-display", "kind": "check", "text": "Checking whether the display is still on", "condition": "@display.on=1", "withinSeconds": 0, "onPass": "tp-selected", "onFail": "tech-manual", "onUnavailable": "tp-selected" },
            { "id": "tp-selected", "kind": "check", "text": "Checking whether the room switched to that computer", "condition": "@test-picture.selected=1", "withinSeconds": 5, "onPass": "tp-direct", "onFail": "not-switched", "onUnavailable": "tp-direct" },
            { "id": "tp-direct", "kind": "ask", "audience": "technician", "text": "Connect that computer straight to the display with a cable that is known to work, and choose that input on the display itself. Do you see the colour bars?", "answers": [
              { "id": "yes", "text": "Yes", "next": "path-fault" }, { "id": "no", "text": "No", "next": "display-fault" }, { "id": "cant", "text": "I can't do that here", "next": "tech-swap" } ] },
            { "id": "tech-swap", "kind": "say", "audience": "technician", "text": "Swap in a source and a signal cable that are known to work. Move one step at a time from the display back to the source, so you know which part it is.", "next": "tech-result" },
            { "id": "tech-result", "kind": "ask", "audience": "technician", "text": "Is there a picture now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "programmer" } ] },
            { "id": "programmer", "kind": "say", "audience": "programmer", "text": "With the slot's signals open, choose the source and watch the route and the display's input feedback. If the command leaves and nothing changes, look at the device's reply in the port traffic.", "next": "escalate", "ifNotAudience": "escalate" },
            { "id": "no-power", "kind": "end", "result": "escalate", "text": "The display has no power. Have building services or an electrician check its power outlet." },
            { "id": "panel-fault", "kind": "end", "result": "escalate", "text": "The display reports that it is on but doesn't even show its own menu. The display itself has the fault." },
            { "id": "source-fault", "kind": "end", "result": "escalate", "text": "The test picture arrives, so the display works. The fault is at the source that shows nothing: that device, its cable or the input it uses." },
            { "id": "tp-cable", "kind": "end", "result": "escalate", "text": "The test picture arrives damaged. Most often that is a cable, an adapter or an extender between that computer and the display: replace them one at a time." },
            { "id": "not-switched", "kind": "end", "result": "escalate", "text": "The room doesn't report that computer as the selected source, so the switching has the fault, not the display. A programmer has to look at the route." },
            { "id": "path-fault", "kind": "end", "result": "escalate", "text": "The computer and the display work when they are connected directly. The fault is between them: a cable, an extender or the switcher." },
            { "id": "display-fault", "kind": "end", "result": "escalate", "text": "Even a computer connected directly gives no picture. The display or that input of it has the fault." },
            { "id": "hand-over", "kind": "end", "result": "escalate", "text": "Thank you, that is all that can be done from the room. A technician has to look at the display." },
            { "id": "escalate", "kind": "end", "result": "escalate", "text": "The display still has no picture." },
            { "id": "fixed", "kind": "end", "result": "fixed", "text": "There is a picture again." }
          ]
        }
        """,
        """
        {
          "id": "no-sound", "title": "No sound in the room", "version": 1,
          "description": "There is a picture, but nothing is heard from the room's speakers.",
          "appliesTo": { "symptoms": ["no-sound"], "failedTests": ["*sound*", "*audio*", "*speaker*"] },
          "steps": [
            { "id": "muted", "kind": "check", "text": "Checking whether the sound is muted", "condition": "@audio.muted=1", "withinSeconds": 0, "onPass": "unmute", "onFail": "volume", "onUnavailable": "volume" },
            { "id": "unmute", "kind": "act", "text": "The room's sound is muted. Unmute it.", "do": "press", "control": "@audio.mute-off", "risk": "low", "approvedFor": ["user", "technician"], "onPass": "ask-unmuted", "onFail": "volume" },
            { "id": "ask-unmuted", "kind": "ask", "audience": "user", "text": "Can you hear it now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "volume" } ], "ifNotAudience": "hand-over" },
            { "id": "volume", "kind": "say", "audience": "user", "text": "On the touch panel, check that the sound isn't muted and turn the volume up to about half. Go up slowly.", "next": "ask-volume", "ifNotAudience": "hand-over" },
            { "id": "ask-volume", "kind": "ask", "audience": "user", "text": "Can you hear it now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "still-low" } ] },
            { "id": "still-low", "kind": "check", "text": "Checking whether the volume went up", "condition": "@audio.low=1", "withinSeconds": 0, "onPass": "volume-stuck", "onFail": "where-from" },
            { "id": "where-from", "kind": "ask", "audience": "user", "text": "Where should the sound come from?", "answers": [
              { "id": "laptop", "text": "A laptop", "next": "laptop" }, { "id": "call", "text": "A video or phone call", "next": "call" }, { "id": "other", "text": "Something else in the room", "next": "other-source" } ] },
            { "id": "laptop", "kind": "say", "audience": "user", "text": "On the laptop, open the sound settings and choose the room or the display as the output, not the laptop's own speakers or headphones. Check that the laptop itself isn't muted and that the video isn't.", "next": "ask-laptop" },
            { "id": "ask-laptop", "kind": "ask", "audience": "user", "text": "Can you hear it now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "laptop-alone" } ] },
            { "id": "laptop-alone", "kind": "ask", "audience": "user", "text": "Choose the laptop's own speakers for a moment and play the same thing. Do you hear it from the laptop?", "answers": [
              { "id": "yes", "text": "Yes", "next": "still-muted" }, { "id": "no", "text": "No", "next": "laptop-silent" } ] },
            { "id": "call", "kind": "say", "audience": "user", "text": "In the call, open the audio settings and choose the room as the speaker. Then ask the other side to say something, in case they are muted.", "next": "ask-final" },
            { "id": "other-source", "kind": "say", "audience": "user", "text": "On the touch panel, choose another source for a moment, then the one you want again, and start playing.", "next": "ask-final" },
            { "id": "ask-final", "kind": "ask", "audience": "user", "text": "Can you hear it now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "still-muted" } ] },
            { "id": "still-muted", "kind": "check", "text": "Checking whether the room is muted after all", "condition": "@audio.muted=1", "withinSeconds": 0, "onPass": "muted-again", "onFail": "tech-which" },
            { "id": "tech-which", "kind": "ask", "audience": "technician", "text": "Play something you know has sound from two different sources. Which are silent?", "answers": [
              { "id": "one", "text": "Only one of them", "next": "tech-one" }, { "id": "all", "text": "Both", "next": "tech-all" } ], "ifNotAudience": "hand-over" },
            { "id": "tech-one", "kind": "say", "audience": "technician", "text": "The speakers and amplifier work, so stay with that source: its own output setting, its cable, and the input level it arrives at in the audio processor.", "next": "tech-result" },
            { "id": "tech-all", "kind": "say", "audience": "technician", "text": "Turn the volume down first. Check that the amplifier is on and shows no protection or fault light, then follow the level meters in the audio processor from input to output and note where the signal stops.", "next": "tech-result" },
            { "id": "tech-result", "kind": "ask", "audience": "technician", "text": "Is there sound now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "escalate" } ] },
            { "id": "volume-stuck", "kind": "end", "result": "escalate", "text": "The room still reports its volume as almost zero after it was turned up, so the fault is in how the volume is controlled, not in what is playing." },
            { "id": "muted-again", "kind": "end", "result": "escalate", "text": "The room reports that its sound is muted, so nothing can be heard from any source. Someone has to find out what keeps it muted." },
            { "id": "laptop-silent", "kind": "end", "result": "not-fixed", "text": "The laptop makes no sound by itself either, so it is the laptop or what it plays, not the room. Try another video or another laptop." },
            { "id": "hand-over", "kind": "end", "result": "escalate", "text": "Thank you, that is all that can be done from the room. A technician has to look at the sound." },
            { "id": "escalate", "kind": "end", "result": "escalate", "text": "There is still no sound." },
            { "id": "fixed", "kind": "end", "result": "fixed", "text": "The sound is back." }
          ]
        }
        """,
        """
        {
          "id": "cant-be-heard", "title": "The other side can't hear us", "version": 1,
          "description": "In a call, people in the room hear the others but aren't heard.",
          "appliesTo": { "symptoms": ["cant-be-heard"], "failedTests": ["*microphone*", "*mic *", "*far end*"] },
          "steps": [
            { "id": "muted", "kind": "check", "text": "Checking whether the microphones are muted", "condition": "@mic.muted=1", "withinSeconds": 0, "onPass": "unmute", "onFail": "call-mute", "onUnavailable": "call-mute" },
            { "id": "unmute", "kind": "act", "text": "The room's microphones are muted. Unmute them? The other side will hear the room.", "do": "press", "control": "@mic.mute-off", "risk": "medium", "approvedFor": ["user", "technician"], "onPass": "ask-unmuted", "onFail": "call-mute" },
            { "id": "ask-unmuted", "kind": "ask", "audience": "user", "text": "Say something. Can they hear you now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "call-mute" } ], "ifNotAudience": "hand-over" },
            { "id": "call-mute", "kind": "say", "audience": "user", "text": "There are often two mutes: one in the call and one for the room. Check that both are off: in the call's window, and on the touch panel or the microphone's own button.", "next": "call-mic", "ifNotAudience": "hand-over" },
            { "id": "call-mic", "kind": "say", "audience": "user", "text": "In the call, open the audio settings and choose the room as the microphone, not a laptop's own. If more than one laptop in the room has joined, mute and silence all but one.", "next": "ask-final" },
            { "id": "ask-final", "kind": "ask", "audience": "user", "text": "Say something. Can they hear you now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "tech-meters" } ] },
            { "id": "tech-meters", "kind": "ask", "audience": "technician", "text": "Speak and watch the microphone's input meter in the audio processor. Does it move?", "answers": [
              { "id": "yes", "text": "Yes", "next": "tech-send" }, { "id": "no", "text": "No", "next": "tech-mic" } ], "ifNotAudience": "hand-over" },
            { "id": "tech-send", "kind": "say", "audience": "technician", "text": "The microphone works. Follow the meters to the output that feeds the call, look for a mute or a turned-down send on the way, and check that the call computer uses that device as its microphone.", "next": "tech-result" },
            { "id": "tech-mic", "kind": "say", "audience": "technician", "text": "Try a microphone that is known to work on the same input. For a wireless one, check its battery and that it is paired; for a wired one, its cable and whether that input supplies the power it needs.", "next": "tech-result" },
            { "id": "tech-result", "kind": "ask", "audience": "technician", "text": "Does the other side hear the room now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "escalate" } ] },
            { "id": "hand-over", "kind": "end", "result": "escalate", "text": "Join the call's sound from one phone or laptop for now. A technician has to look at the microphones." },
            { "id": "escalate", "kind": "end", "result": "escalate", "text": "The other side still can't hear the room." },
            { "id": "fixed", "kind": "end", "result": "fixed", "text": "The other side can hear the room." }
          ]
        }
        """,
        """
        {
          "id": "laptop-wont-share", "title": "A laptop won't share its screen", "version": 1,
          "description": "Someone connected a laptop by cable or wirelessly and it doesn't appear on the display.",
          "appliesTo": { "symptoms": ["cant-share"], "failedTests": ["*laptop*", "*share*", "*presentation*"] },
          "steps": [
            { "id": "display-on", "kind": "check", "text": "Checking whether the display is on", "condition": "@display.on=1", "withinSeconds": 0, "onPass": "how", "onFail": "turn-on", "onUnavailable": "how" },
            { "id": "turn-on", "kind": "act", "text": "The display is off, so nothing can appear on it. Turn it on.", "do": "press", "control": "@display.power-on", "risk": "low", "approvedFor": ["user", "technician"], "onPass": "came-on", "onFail": "how" },
            { "id": "came-on", "kind": "check", "text": "Waiting for the display to come on", "condition": "@display.on=1", "withinSeconds": 45, "onPass": "how", "onFail": "still-off" },
            { "id": "how", "kind": "ask", "audience": "user", "text": "How are you connecting the laptop?", "answers": [
              { "id": "cable", "text": "With a cable", "next": "cable" }, { "id": "wireless", "text": "Without a cable", "next": "wireless" } ], "ifNotAudience": "hand-over" },
            { "id": "cable", "kind": "say", "audience": "user", "text": "Push the cable in firmly at the laptop and at the table. If you use an adapter, take it out and put it back in. Then choose the laptop on the touch panel.", "next": "ask-cable" },
            { "id": "ask-cable", "kind": "ask", "audience": "user", "text": "Is the laptop on the display now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "display-mode" } ] },
            { "id": "display-mode", "kind": "say", "audience": "user", "text": "Tell the laptop to use the second screen. On Windows press the Windows key and P together and choose Duplicate. On a Mac open System Settings, Displays, and turn on mirroring.", "next": "ask-mode" },
            { "id": "wireless", "kind": "say", "audience": "user", "text": "Check that the laptop is on the network the room's instructions ask for, that you picked this room's name, and that you typed the code that is on the display right now. Turn a VPN off for a moment if you may.", "next": "ask-mode" },
            { "id": "ask-mode", "kind": "ask", "audience": "user", "text": "Is the laptop on the display now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "other-laptop" } ] },
            { "id": "other-laptop", "kind": "ask", "audience": "user", "text": "If someone else has a laptop, try that one the same way. Does it work?", "answers": [
              { "id": "yes", "text": "Yes, that one works", "next": "use-other" }, { "id": "no", "text": "No, that one doesn't either", "next": "tp-open" }, { "id": "none", "text": "There is no other laptop", "next": "tp-open" } ] },
            { "id": "tp-open", "kind": "say", "audience": "technician", "testPicture": true, "text": "Open OpenVP's test picture on the laptop that won't share. Say on the page which source the laptop is, and make it full screen. If the laptop can't open it, just go on.", "next": "tp-check", "ifNotAudience": "hand-over" },
            { "id": "tp-check", "kind": "check", "text": "Checking whether the test picture is open", "condition": "@test-picture.open=1", "withinSeconds": 15, "onPass": "tp-show", "onFail": "tech-direct" },
            { "id": "tp-show", "kind": "act", "text": "Switch the room to the laptop with the test picture? It replaces what is on the display.", "do": "show", "risk": "medium", "approvedFor": ["technician"], "onPass": "tp-seen", "onFail": "tp-by-hand" },
            { "id": "tp-by-hand", "kind": "say", "audience": "technician", "text": "On the touch panel, choose the laptop.", "next": "tp-seen" },
            { "id": "tp-seen", "kind": "ask", "audience": "technician", "text": "Give it a few seconds. Do you see the colour bars on the display?", "answers": [
              { "id": "yes", "text": "Yes", "next": "tp-share" }, { "id": "no", "text": "No", "next": "tp-still" } ] },
            { "id": "tp-share", "kind": "ask", "audience": "technician", "text": "So the laptop's connection and the room work. Now open what should be shown and share the whole screen, not one window. Is it on the display?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "program-fault" } ] },
            { "id": "tp-still", "kind": "check", "text": "Checking whether the laptop still shows the test picture", "condition": "@test-picture.open=1", "withinSeconds": 0, "onPass": "tp-selected", "onFail": "tech-direct" },
            { "id": "tp-selected", "kind": "check", "text": "Checking whether the room switched to the laptop", "condition": "@test-picture.selected=1", "withinSeconds": 5, "onPass": "tech-direct", "onFail": "not-switched", "onUnavailable": "tech-direct" },
            { "id": "tech-direct", "kind": "ask", "audience": "technician", "text": "Try a laptop and signal cable that are known to work, first at the table, then directly at the input it runs to. Where does it work?", "answers": [
              { "id": "both", "text": "At both: the visitor's laptop or adapter is the cause", "next": "use-other" }, { "id": "direct", "text": "Only directly", "next": "tech-run" }, { "id": "neither", "text": "At neither", "next": "escalate" } ], "ifNotAudience": "hand-over" },
            { "id": "still-off", "kind": "end", "result": "not-fixed", "text": "The display doesn't come on, so the laptop isn't the cause. Go on with \"No picture on the display\"." },
            { "id": "program-fault", "kind": "end", "result": "not-fixed", "text": "The laptop's test picture arrives, so the cable and the room work. What doesn't appear is the program on the laptop: have IT look at how it shares." },
            { "id": "not-switched", "kind": "end", "result": "escalate", "text": "The laptop shows the test picture, but the room doesn't report the laptop as the selected source. The switching has the fault: a programmer has to look at the route." },
            { "id": "tech-run", "kind": "end", "result": "escalate", "text": "The connection between the table and the equipment has a fault. The cable or extender there has to be replaced." },
            { "id": "hand-over", "kind": "end", "result": "escalate", "text": "Send the file to someone whose laptop works, or share it in the call, and go on with the meeting. A technician has to look at the room's connection." },
            { "id": "escalate", "kind": "end", "result": "escalate", "text": "No laptop can share in this room." },
            { "id": "use-other", "kind": "end", "result": "not-fixed", "text": "The room works; it is this laptop or its adapter. Use the other one for now and have IT look at this one." },
            { "id": "fixed", "kind": "end", "result": "fixed", "text": "The laptop is on the display." }
          ]
        }
        """,
        """
        {
          "id": "touch-panel-offline", "title": "The touch panel is blank or offline", "version": 1,
          "description": "The panel is dark, frozen, or says it is disconnected.",
          "appliesTo": { "symptoms": ["panel-offline", "no-control"], "deviceKinds": ["touch-panel"], "alertKinds": ["device.offline"], "failedTests": ["*panel*"] },
          "steps": [
            { "id": "online", "kind": "check", "text": "Checking whether the panel is connected", "condition": "@device.online=1", "withinSeconds": 0, "onPass": "connected", "onFail": "looks", "onUnavailable": "looks" },
            { "id": "connected", "kind": "ask", "audience": "user", "text": "The panel is connected to the room. Touch it and wait a few seconds. Does it react?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "looks" } ], "ifNotAudience": "hand-over" },
            { "id": "looks", "kind": "ask", "audience": "user", "text": "What does the panel look like?", "answers": [
              { "id": "dark", "text": "Dark", "next": "wake" }, { "id": "message", "text": "It shows a message such as \"offline\" or \"connecting\"", "next": "wait-online" }, { "id": "frozen", "text": "It shows its page but doesn't react", "next": "tech-look" } ], "ifNotAudience": "hand-over" },
            { "id": "wake", "kind": "say", "audience": "user", "text": "Touch the middle of the screen and wait ten seconds: it may be asleep. If it is a loose tablet, put it back on its stand so it can charge.", "next": "ask-awake" },
            { "id": "ask-awake", "kind": "ask", "audience": "user", "text": "Does it show the room's page now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "message", "text": "It shows a message", "next": "wait-online" }, { "id": "no", "text": "No, still dark", "next": "tech-look" } ] },
            { "id": "wait-online", "kind": "check", "text": "Waiting for the panel to come back. This can take two minutes after the network was interrupted.", "condition": "@device.online=1 for 5s", "withinSeconds": 120, "onPass": "connected", "onFail": "program", "onUnavailable": "program" },
            { "id": "program", "kind": "check", "text": "Checking whether the room's program is running", "condition": "@program.running=1", "withinSeconds": 0, "onPass": "tech-look", "onFail": "restart" },
            { "id": "restart", "kind": "act", "text": "The room's program isn't running, so no panel can connect. Restart it? Everything in the room is interrupted for a minute.", "do": "restart", "risk": "medium", "approvedFor": ["technician"], "onPass": "wait-again", "onFail": "hand-over" },
            { "id": "wait-again", "kind": "check", "text": "Waiting for the panel to connect again", "condition": "@device.online=1 for 5s", "withinSeconds": 120, "onPass": "fixed", "onFail": "tech-look" },
            { "id": "tech-look", "kind": "say", "audience": "technician", "text": "Check that the panel gets its power over the network cable: the light at its port on the switch, and another port or cable that is known to work. Then check its address and that it points at this processor with the right IP ID.", "next": "tech-result", "ifNotAudience": "hand-over" },
            { "id": "tech-result", "kind": "ask", "audience": "technician", "text": "Is the panel back?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "escalate" } ] },
            { "id": "hand-over", "kind": "end", "result": "escalate", "text": "A technician has to look at the panel. If the room has a keypad or a remote, you can use that for now." },
            { "id": "escalate", "kind": "end", "result": "escalate", "text": "The panel doesn't come back." },
            { "id": "fixed", "kind": "end", "result": "fixed", "text": "The touch panel works again." }
          ]
        }
        """,
        """
        {
          "id": "device-not-answering", "title": "A device isn't answering", "version": 1,
          "description": "OpenVP or the room's program can't reach a device.",
          "appliesTo": { "symptoms": ["device-not-answering"], "alertKinds": ["device.offline"], "failedTests": ["*online*", "*connect*"] },
          "steps": [
            { "id": "wait", "kind": "check", "text": "Checking whether the device comes back by itself", "condition": "@device.online=1 for 5s", "withinSeconds": 30, "onPass": "back", "onFail": "looks", "onUnavailable": "looks" },
            { "id": "looks", "kind": "ask", "audience": "user", "text": "Without touching it: does the device look on? A light or a picture is enough.", "answers": [
              { "id": "on", "text": "Yes, it looks on", "next": "tech-network" }, { "id": "off", "text": "No, it looks off", "next": "button" }, { "id": "unknown", "text": "I can't see it", "next": "tech-network" } ], "ifNotAudience": "hand-over" },
            { "id": "button", "kind": "say", "audience": "user", "text": "If it has a power button you can reach from the floor, press it once and wait a minute. Leave it if it is high up, in a locked cabinet, or you aren't sure which one it is.", "next": "wait-button" },
            { "id": "wait-button", "kind": "check", "text": "Waiting for the device to answer", "condition": "@device.online=1 for 5s", "withinSeconds": 90, "onPass": "back", "onFail": "tech-network" },
            { "id": "tech-network", "kind": "ask", "audience": "technician", "text": "Look at the device's network port on the switch, or at its serial cable. Is there a link?", "answers": [
              { "id": "link", "text": "Yes", "next": "tech-address" }, { "id": "no-link", "text": "No", "next": "tech-cable" }, { "id": "serial", "text": "It is a serial device", "next": "tech-serial" } ], "ifNotAudience": "hand-over" },
            { "id": "tech-cable", "kind": "say", "audience": "technician", "text": "Try a network cable and a switch port that are known to work. If there is still no link, restart the device with its own power button.", "next": "tech-result" },
            { "id": "tech-address", "kind": "say", "audience": "technician", "text": "Check that the device still has the address the program uses, that nothing else has the same one, and that its setting for being controlled over the network is on. A replaced or reset device often has lost both.", "next": "tech-result" },
            { "id": "tech-serial", "kind": "say", "audience": "technician", "text": "Check the plug at both ends and that the speed and other port settings are the same in the device and the program. Then look at the port traffic: sent but no answer points to the cable or the device.", "next": "tech-result" },
            { "id": "tech-result", "kind": "check", "text": "Checking whether the device answers", "condition": "@device.online=1 for 5s", "withinSeconds": 60, "onPass": "back", "onFail": "tech-ask" },
            { "id": "tech-ask", "kind": "ask", "audience": "technician", "text": "Does the device do what the room asks of it now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "back" }, { "id": "no", "text": "No", "next": "programmer" } ] },
            { "id": "programmer", "kind": "say", "audience": "programmer", "text": "Compare the port traffic with the device's protocol: what the program sends, whether an answer comes, and whether the program connects again after the connection was lost.", "next": "escalate", "ifNotAudience": "escalate" },
            { "id": "hand-over", "kind": "end", "result": "escalate", "text": "Thank you. A technician has to look at the device." },
            { "id": "escalate", "kind": "end", "result": "escalate", "text": "The device still doesn't answer." },
            { "id": "back", "kind": "end", "result": "fixed", "text": "The device answers again." }
          ]
        }
        """,
        """
        {
          "id": "room-wont-turn-on", "title": "The room won't turn on", "version": 1,
          "description": "Pressing On does nothing, or only part of the room comes on.",
          "appliesTo": { "symptoms": ["wont-turn-on", "no-control"], "failedTests": ["*power on*", "*turn on*", "*room on*", "*start up*"] },
          "steps": [
            { "id": "program", "kind": "check", "text": "Checking whether the room's program is running", "condition": "@program.running=1", "withinSeconds": 0, "onPass": "press", "onFail": "restart" },
            { "id": "press", "kind": "act", "text": "Turn the room on from here. The display and sound come on in the room.", "do": "press", "control": "@room.power-on", "risk": "medium", "approvedFor": ["user", "technician"], "onPass": "came-on", "onFail": "by-hand" },
            { "id": "came-on", "kind": "check", "text": "Waiting for the room to come on", "condition": "@room.on=1", "withinSeconds": 60, "onPass": "ask-on", "onFail": "by-hand", "onUnavailable": "ask-on" },
            { "id": "ask-on", "kind": "ask", "audience": "user", "text": "Did the room come on?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "part", "text": "Only part of it", "next": "part" }, { "id": "no", "text": "No", "next": "by-hand" } ], "ifNotAudience": "hand-over" },
            { "id": "by-hand", "kind": "say", "audience": "user", "text": "Touch the panel to wake it, press On once, and wait a full minute without pressing again: a second press can turn the room off again.", "next": "ask-by-hand", "ifNotAudience": "hand-over" },
            { "id": "ask-by-hand", "kind": "ask", "audience": "user", "text": "Did the room come on?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "part", "text": "Only part of it", "next": "part" }, { "id": "no", "text": "No, nothing happened", "next": "tech-restart-ask" } ] },
            { "id": "part", "kind": "end", "result": "not-fixed", "text": "The room is on but something in it isn't. Go on with the fix for what is missing: no picture, no sound, or a device that isn't answering." },
            { "id": "tech-restart-ask", "kind": "ask", "audience": "technician", "text": "Look at the slot's log while someone presses On. Does the press arrive?", "answers": [
              { "id": "yes", "text": "Yes, but nothing follows", "next": "restart" }, { "id": "no", "text": "No", "next": "panel" } ], "ifNotAudience": "hand-over" },
            { "id": "restart", "kind": "act", "text": "Restart the room's program? Everything in the room is interrupted for a minute, so not during a meeting.", "do": "restart", "risk": "medium", "approvedFor": ["technician"], "onPass": "running", "onFail": "escalate", "onUnavailable": "hand-over" },
            { "id": "running", "kind": "check", "text": "Waiting for the program to run", "condition": "@program.running=1 for 5s", "withinSeconds": 60, "onPass": "ask-restarted", "onFail": "escalate" },
            { "id": "ask-restarted", "kind": "ask", "audience": "technician", "text": "Press On and wait a minute. Did the room come on?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "programmer" } ] },
            { "id": "programmer", "kind": "say", "audience": "programmer", "text": "Trace the press of On and follow it to the first thing that should happen and doesn't: often an interlock, a wait for a device's answer, or a schedule that holds the room off.", "next": "escalate", "ifNotAudience": "escalate" },
            { "id": "panel", "kind": "end", "result": "not-fixed", "text": "The press doesn't reach the program, so the panel is the problem. Go on with \"The touch panel is blank or offline\"." },
            { "id": "hand-over", "kind": "end", "result": "escalate", "text": "A technician has to look at the room. If you have a meeting now, please use another room." },
            { "id": "escalate", "kind": "end", "result": "escalate", "text": "The room still doesn't turn on." },
            { "id": "fixed", "kind": "end", "result": "fixed", "text": "The room is on." }
          ]
        }
        """,
        """
        {
          "id": "program-stopped", "title": "The room's program has stopped", "version": 1,
          "description": "The program faulted, was restarted too often, or is stuck, so nothing in the room can be controlled.",
          "appliesTo": { "symptoms": ["program-stopped"], "alertKinds": ["slot.fault", "slot.stuck", "crash.giveup", "restore.failed"] },
          "steps": [
            { "id": "running", "kind": "check", "text": "Checking whether the program is running", "condition": "@program.running=1", "withinSeconds": 10, "onPass": "stuck", "onFail": "log" },
            { "id": "stuck", "kind": "ask", "audience": "technician", "text": "The program says it is running. Does the room react to its touch panel?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "log" } ], "ifNotAudience": "hand-over" },
            { "id": "log", "kind": "say", "audience": "technician", "text": "Before restarting, save the slot's log and note the last errors. They are the best clue to why it stopped.", "next": "in-use", "ifNotAudience": "hand-over" },
            { "id": "in-use", "kind": "ask", "audience": "technician", "text": "Is the room free, or do the people in it agree to a one-minute interruption?", "answers": [
              { "id": "yes", "text": "Yes", "next": "restart" }, { "id": "no", "text": "No", "next": "later" } ] },
            { "id": "restart", "kind": "act", "text": "Restart the program. What is showing or playing in the room may stop.", "do": "restart", "risk": "medium", "approvedFor": ["technician"], "onPass": "stays-up", "onFail": "programmer", "onUnavailable": "escalate" },
            { "id": "stays-up", "kind": "check", "text": "Watching whether it keeps running for a minute", "condition": "@program.running=1 for 60s", "withinSeconds": 90, "onPass": "reacts", "onFail": "programmer" },
            { "id": "reacts", "kind": "ask", "audience": "technician", "text": "Does the room react to its touch panel now?", "answers": [
              { "id": "yes", "text": "Yes", "next": "fixed" }, { "id": "no", "text": "No", "next": "programmer" } ] },
            { "id": "programmer", "kind": "say", "audience": "programmer", "text": "Look at the exceptions the program threw and at what changed last: a new program version, a changed file, or a device it now waits for. Going back to the version that worked is often the quickest way to get the room back.", "next": "escalate", "ifNotAudience": "escalate" },
            { "id": "later", "kind": "end", "result": "not-fixed", "text": "Restart the program when the room is free." },
            { "id": "hand-over", "kind": "end", "result": "escalate", "text": "The room's program needs a technician. If you have a meeting now, please use another room." },
            { "id": "escalate", "kind": "end", "result": "escalate", "text": "The program doesn't run properly." },
            { "id": "fixed", "kind": "end", "result": "fixed", "text": "The program is running and the room reacts." }
          ]
        }
        """,
    ];
}
