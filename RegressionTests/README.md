# Regression tests

Tests for the fix branches on this fork. They run the real code against a local SABR/HTTP server and a stand-in for yt-dlp, without network access. Windows only.

The app keeps its data in `%AppData%\VRCVideoCacher`, so the tests refuse to start if that folder belongs to a real installation.

Point `VvcRoot` at the checkout to test, for example a worktree of a fix branch:

```
dotnet build RegressionTests/VRCVideoCacher.Tests -c Release -p:SelfContained=false -p:PublishSingleFile=false -p:VvcRoot=C:/src/VRCVideoCacher
dotnet test RegressionTests/VRCVideoCacher.Tests -c Release --no-build
```

Without `VvcRoot`, they run against this branch, which is plain `main`, and all of them fail, except `YtdlpRunsWithCookiesStillTakeTurns`, which guards behaviour that has to stay.

| Test | Branch |
| --- | --- |
| `ToolChecksSurviveBeingOffline`, `UpdateCheckSurvivesBeingOffline` | `fix/startup-offline` |
| `ChannelLivePagesDoNotShareASession` | `fix/live-page-session` |
| `VodFetchSurvivesASilentConnection` | `fix/sabr-stalled-connection` |
| `LiveSurvivesAPlayerReload` | `fix/live-player-reload` |
| `DeadLiveSessionIsReplacedOnTheNextRequest` | `fix/dead-live-session` |
| `VodFetchRestartsAfterItDied` | `fix/vod-fetch-restart` |
| `SlowDirectDownloadIsNotCutOff` | `fix/slow-direct-downloads` |
| `FailedYtdlpUpdateKeepsTheWorkingOne` | `fix/interrupted-tool-update` |
| `EvictionSkipsAFileThatIsBeingPlayed` | `fix/cached-file-in-use` |
| `BrokenConfigIsKept` | `fix/keep-broken-config` |
| `PlayingACachedVideoProtectsItFromEviction` | `fix/cache-eviction-order` |
| `PlaybackDoesNotWaitForADownloadWithoutCookies`, `YtdlpRunsWithCookiesStillTakeTurns` | `fix/downloads-block-playback` |
| `FailedDownloadLeavesNothingInTemp` | `fix/leftover-temp-files` |
| `ChattyYtdlpDoesNotBlockTheQueue` | `fix/vrdancing-download-hang` |
| `UpdatedStubDoesNotReplaceTheOriginalBackup` | `fix/keep-original-ytdlp` |
| `PyPyDanceErrorIsNotAVideoId` | `fix/pypydance-failed-lookup` |
| `UnreachableRedirectCheckKeepsTheUrl` | `fix/redirect-check-failure` |
| `FailedFallbackIsNotAnsweredAsAUrl` | `fix/failed-fallback-response` |
| `CachedVideoIsNotDownloadedAgain` | `fix/skip-cached-downloads` |
| `InterruptedCacheWriteIsCleanedUp` | `fix/unfinished-cache-files` |
| `OneBadPreCacheListDoesNotStopStartup` | `fix/precache-list-failure` |
