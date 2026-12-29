# PC Remote design approvals

Read this record before editing the PC dashboard, iPhone remote, or shared styles. After the user explicitly approves a design or revision, add an entry with the date, the screens reviewed, what they approved, and the specific checks that should catch regressions. Record concerns and unreviewed changes separately from approvals.

## Approved direction

- **Standalone preview.** The user liked the layout and asked for a softer font. Keep rounded Nunito, with readable weights and enough room for long labels and track names.
- **Design review prototype.** The user approved the quieter Home layout with playback first and a small Quick access section, and asked to connect it to the app. Keep a dedicated Controls screen, five consistent destinations, and a fixed place for the connection status. Keep Studio, Arcane, Adventure Time, and Berk available in Settings.

## Approved live revision · 2026-12-29

The user approved the corrected button spacing and Studio theme on both the PC and iPhone. Keep the shared spacing scale and the Studio foreground/background pairs below. They reported a separate issue with PC routing, which was outside this visual approval.

- Use a shared button gap within groups and a larger gap between groups. Keep tap targets at least 44 CSS pixels and check that controls fit at 320 px.
- Pair each surface with its own foreground colors. Keep Studio dashboard text dark on light panels and playback text light on the dark player. Check computed contrast on actual rendered screens, including the pairing card, buttons, form labels, message actions, and focus indicators.
- Before asking for approval, review live desktop and phone screens as well as the mockup. Check the status label and navigation on Home, Controls, Chat, Personal, and Settings. Include compact density and at least one light and one dark theme.

## Approved shared header · 2026-12-29

The user reported that the top bar alternated between the Windows hostname and PC Remote. Keep one shared header with the PC Remote wordmark and live connection status. Verify that the wordmark, status placement, and header height stay consistent through navigation and status refreshes. The user approved the shared header on both the PC and iPhone.

Before release, check that tapping a tab or a quick-access link leaves the heading free of focus outlines. Keyboard navigation should still move focus to the destination heading and use the active theme's focus color.
