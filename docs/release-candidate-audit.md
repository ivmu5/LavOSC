# Migration release-candidate audit

Application version: 1.26.12.0. UI packages remain pinned to 1.26.12.7. Core/module project version defaults are intentionally unchanged (0.1.0); the manual release workflow accepts the four-component app tag as well as existing three-component tags. No tag or release is created here.

Changes after static review:
- Cancel stale vJoy work when output sessions or device options change. Ignore stale completion and progress; dispose unclaimed native handles.
- Isolate cleanup failures so receiver/module teardown and scope disposal still run. Join pending preparation and give DNS deregistration a bounded wait.
- Apply current client feedback routing before preference persistence; retry persistence after failure. Remove legacy client preference fallback.
- Guard startup failure and appearance timer errors; update README.
- Add an executable resource/serial-job cancellation regression check to the existing state test job.

Verification gates before release:
1. All stacked PRs and merged master must pass portable behavioral tests and Windows build.
2. Run Windows publish manually without creating a release tag; verify executable, logo resources and displayed version.
3. On Windows, test first start, rapid start/stop, occupied port, client access rules and feedback, module pinning, back/forward, fullscreen and resize, settings accordion, theme changes and restart persistence.
4. With real vJoy hardware/driver, exercise wheel/pedals together, cancellation during preparation, stale session replacement, blocked clients, minimize/restore and close during native acquisition.
5. Measure idle and active CPU, memory, frame rates and OSC latency before making performance claims.

Remaining limitations: four section views are retained by the window; their page visual subscriptions are lifecycle-managed. OS-level elevated utility operations are not transactional, and an external process may outlive cancellation. No real-device or visual verification is performed by this static audit. Native DNS callback completion is not guaranteed by the bounded shutdown wait.
