# Changelog

## [1.0.5] - 2026-11-27
### Changed
- setup mod

## [1.0.4] - 2026-11-27
### Changed
- setup mod

## [1.0.3] - 2026-11-27
### Changed
- setup mod

## [1.0.2] - 2026-11-27
### Changed
- setup mod

## [1.0.1] - 2026-11-27

### Fixed
- Fixed voice transmission not reaching other players by hooking BasePreprocessingPipeline instead of WebRtcPreprocessingPipeline
- Proper frame modification in both prefix and postfix hooks to ensure modified audio reaches network transmission

### Added
- Comprehensive logging for voice pipeline diagnostics
- Support for optional local voice monitor with headphone feedback

### Changed
- Reverted from complex multi-method detection to stable BasePreprocessingPipeline.PreprocessAudioFrame hook
- Improved frame processing with both before and after pipeline hooks

## [1.0.0] - Initial Release

### Added
- Initial POGVoiceChanger mod implementation
- Goblin voice effect with pitch shifting and saturation
- POGConfig integration for in-game settings panel
- Local voice monitor feature
