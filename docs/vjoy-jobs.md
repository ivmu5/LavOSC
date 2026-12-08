# Scheduled vJoy preparation

The application DI scope owns one Laveyana resource coordinator and job scheduler. The window owns a vJoy job group. A serial job requests one CPU, one read and one write permit for driver discovery/configuration/acquisition. The global CPU budget leaves one logical worker free where possible; OSC reception and output writes do not acquire scheduler permits.

Preparation and native output acquisition run off the UI thread, with cooperative checkpoints before driver work and before acquisition. The library's job notification adapter exposes cancellation and pause/resume, with Russian labels. Pause is honored at safe boundaries, not in the middle of driver configuration. Job status refers to background preparation; final session attachment can fail separately and reports that error.

The UI waits for terminal job completion even after cancellation, so native outputs created just before cancellation are disposed or transferred exactly once. The window requests group stop, joins jobs and UI completion, then disposes the workspace and application scope.

Existing external elevated vJoy configuration processes cannot be rolled back by cancellation. The existing OS-level tool timeout and cancellation behavior is unchanged; after cancellation or timeout, an external configuration utility may still be running. Test real vJoy hardware, UAC, failure paths, cancellation and close during setup on Windows before release.
