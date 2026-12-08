# Page lifecycle migration

Each top-level section has one typed navigation address and a library-managed page scope. Navigation uses SingleInScope so changing a selected module or client does not create duplicate history entries for the same window-owned view. Module/client selection remains local to the section; Back/Forward operates between sections, not between individual selection changes.

The four existing views remain window-owned because they share live controls and OSC session state. Page contexts and their frame subscriptions are transient; leaving a page suspends/disposes its visual work and recreates it on return. The active page tracks the shared animation coordinator's visibility. Dashboard and module gauges run at up to 20 Hz; client traffic at 2 Hz; settings status at 4 Hz. Diagnostics formatting is skipped until expanded. Hidden gauges are not redrawn.

OSC reception, blocked-source checks, pending vJoy connections and client synchronization are independent of page visibility. Model collection bindings may still receive data changes when detached. Further separation into page-owned view factories and models is not part of this step.

Windows validation: switch repeatedly between all four sections, use Back/Forward and module/client links, reopen diagnostics, minimize/restore while OSC is active, verify no extra visual subscriptions after navigation, and close during vJoy preparation.
