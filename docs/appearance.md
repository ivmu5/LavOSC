# Appearance migration

The library's appearance editor supplies system, light, dark and AMOLED modes, built-in Laveyana/Ocean/Warm/Mint presets, custom palette selection and HEX editing. UiThemePreferences stores the settings under lavosc.ui. Inter remains the application font. The settings panel uses adaptive navigation with scrollable content and retained sections.

Theme changes are coalesced at 100 ms and preferences are saved after 400 ms of inactivity or during orderly shutdown. Dynamic semantic resources also apply to list selection and status triggers; custom steering graphics use the window theme, and the Windows chrome and native root theme follow the same settings. No application-owned copy of the palette is maintained.

Test light/dark/system changes, AMOLED, custom HEX, repeated picker drags, navigation and resizing, selected list rows, gauge redraw, foreground/background contrast, and restart persistence on Windows. The numerical intervals are configuration values, not measured performance.
