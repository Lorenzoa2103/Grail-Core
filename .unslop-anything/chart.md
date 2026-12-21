# Grail — Unslop Chart

## Platforms & Stack
- **Dashboard Web** (`src/Grail.Dashboard`): Angular 22 standalone, Tailwind CSS 4, Lucide Icons (`@ng-icons/lucide`), Spartan UI Brain (`@spartan-ng/brain`).
- **Desktop App & Voice Widget** (`src/Grail.App`): C# / .NET 10 WPF, WPF-UI 4.3.0 (Fluent Design / Windows 11 Mica).

## Top Tasks
- Remote PC2 control, live screen projection (Tailscale direct), Gemini Live voice (green ON / red OFF), quick commands, and emergency kill switch.
- Encrypted PC reports, diff comparison, audit log, settings search + pinning, dependencies install.

## Brand & Explicit Direction (2026-12-21)
- **Dashboard**: Liquid Glass JARVIS + Dark Bento Glow, dark mode default, light mode preserved and accessible.
- **Voice Widget**: Liquid Glass JARVIS, emerald green mic when active, crimson red mic when off.
- **WPF Main App**: Clean Windows 11 Fluent Mica with Grail sapphire/cyan accents (`#0369A1` light / `#38BDF8` dark), zero video-game neon.
- **Copy tone**: Warm Human Italian, generic product reference **Muse** (never personal names).

## Accepted / Waived Rules
- `slop-gradient` (`styles.css`): subtle cyan/violet ambient washes (4%–9% opacity) explicitly requested for Liquid Glass JARVIS + Dark Bento Glow direction.
- `glass-everywhere` (`styles.css`): translucent frosted glass cards (`backdrop-filter: blur(18px)`) explicitly requested for Liquid Glass dashboard direction.
- `glow-shadow` (`styles.css`): restrained glow restricted to primary orb, active hover buttons, voice capsule, and live screen bezel (never on body paragraphs).
- `status-dot` (`styles.css`): `.grail-dot` is always paired with explicit Italian status text labels.
