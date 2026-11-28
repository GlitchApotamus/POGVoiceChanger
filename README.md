# POGVoiceChanger

Make your in-game voice sound like a goblin. The effect is applied to your outgoing voice transmission, so other players will hear your modified voice.

## Features

- Goblin-style pitch-shift and raspy saturation on your outgoing voice
- Effect is transmitted to other players in the game session
- Optional local voice monitor to hear your processed mic output in real time
- Adjustable intensity via POGConfig mod settings panel
- Built-in diagnostics to verify voice processing and transmission

## How to use

1. Install the mod in your Pit of Goblin MelonLoader setup.
2. Open the mod settings panel (POGConfig) for POGVoiceChanger.
3. Set the voice intensity to a value above 0% to enable the effect.
4. Optionally enable the local voice monitor and use headphones to avoid feedback.
5. Other players will hear your goblin voice effect when you speak.

## Voice Processing Pipeline

When enabled, POGVoiceChanger:
1. Hooks into the Dissonance voice system's `WebRtcPreprocessingPipeline.PreprocessAudioFrame` method
2. Applies a 4-semitone pitch shift with vibrato and raspy saturation to microphone frames
3. Modifies the audio frames *before* WebRTC encoding and network transmission
4. The modified frames are sent to other players in the session

The local voice monitor (optional) lets you hear your processed voice in real time, but this is **separate** from transmission—other players always hear the processed version being transmitted, regardless of whether local monitoring is enabled.

## Troubleshooting

### "My voice isn't being modified"
1. Check that intensity is set above 0% in the POGConfig panel
2. Check the MelonLoader console for messages from POGVoiceChanger
3. The mod should log:
   - "Installed voice pipeline diagnostic..."
   - "WebRtcPreprocessingPipeline.PreprocessAudioFrame was invoked..."
   - "Installed goblin voice processing at XYZ% intensity..."

If you don't see these messages, the mod may not have initialized properly. Restart the game.

### "Local voice monitor doesn't work"
- Enable the local voice monitor toggle in POGConfig
- Use headphones to avoid microphone feedback
- If nothing plays, check game audio settings to ensure speakers/headphones are configured

### "Mod loaded but console is empty"
- The mod logs to MelonLoader's console. If you don't see any POGVoiceChanger messages, the hooks may not have installed
- Check if Dissonance voice is loaded (you should see voice-related messages from other mods)
- Verify the game version hasn't changed the voice system API

## Mod details

- Project: POGVoiceChanger
- Author: GlitchApotamus

## Configuration

Settings are stored in `\UserData\ModManager\POGVoiceChanger\config.json`:
- `Intensity`: 0-100% - strength of the goblin voice effect
- `LocalVoiceMonitorEnabled`: true/false - hear your processed voice in real time
- `DebugLogging`: true/false - Check diagnostic logs for errors to report on github
