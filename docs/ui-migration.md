# Laveyana.Maui.UI migration

This first architecture change pins the UI packages to 1.26.12.8 and replaces the local window chrome, palette, adaptive card grid and page-switching stack. Workspace and navigation own presentation; the OSC receiver, routing, module instances and vJoy sessions retain their existing lifetimes. Frame callbacks refresh visual state only; the existing independent timer still performs blocked-client and output maintenance.

The initial theme is the library's dark Laveyana preset. Theme editing, generated observable models, collection projections, page-scoped visual lifetimes, and migration of vJoy setup to the job scheduler are subsequent work; do not treat them as implemented. Catalog and dashboard layouts remain application-specific. Native title bar/fullscreen, resizing, settings section retention, network operation while minimized and shutdown during vJoy preparation require on-device verification.

No compatibility layer for the removed local UI classes is provided.
