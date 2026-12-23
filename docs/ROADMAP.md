# Roadmap

Ideas and requests for later, roughly in priority order.

## Done

- 0.2.0: tray icon, flyout panel that stays above everything, global hotkey with capture, immediate Borderless and Always on top switches, start with Windows, single instance.
- 0.2.1–0.2.3: "No window selected" placeholder and disabled window options until one is picked, notifications at the top (30 seconds; errors stay until closed), dropdowns stay above the flyout.
- 0.3.0: Borderless and Always on top are staged with the size and zone and take effect on Apply.
- 0.4.0: size list with standard sizes and the ones you have applied, most used first; badges for the current and most used sizes; a more compact panel; success messages close after 15 seconds; settings kept in `%APPDATA%\Guillotine`; View on GitHub in the tray menu.

## From the original handoff

- **Keep in place** switch in the app: re-apply when the game moves, resizes or resets its window (the CLI already has `apply --hold`).
- **Auto-apply** when a configured game launches.
- **Remember** the last-used zone and size per game.
- **More hotkeys** to apply a zone or toggle borderless and always on top (the flyout hotkey is done).
- More zones, such as quarter-screen or a custom offset.
