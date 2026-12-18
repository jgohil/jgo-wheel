# JGo Wheel

Force feedback and steering for a Logitech G29 on The JGo Show, a private FiveM server. It runs beside the game on your PC, reads the wheel and pedals, and turns what the game sends back into force in your hands.

## Get it

1. Download `JGoWheel.zip` from the [latest release](https://github.com/jgohil/jgo-wheel/releases/latest).
2. Unzip it anywhere you like, for example `Documents\JGo Wheel`.
3. You need Logitech G HUB installed, or the wheel has no force feedback.

## Use it

1. Start FiveM and join the server.
2. Double-click `JGoWheel.exe`. It opens minimized; close its window to turn the wheel off.
3. In the game, open vMenu, then The JGo Show, then Steering wheel, and tick **Wheel on**.

The first time, Windows may say "Windows protected your PC": click **More info**, then **Run anyway**. The program is not signed.

## Good to know

- It only works on The JGo Show: the server runs the game side that it talks to.
- It talks only to the game on your own PC. Anything else that tries to connect is turned away.
- `settings.json` is set for a G29. The feel can be changed in the game's Steering wheel menu.
- `wheel.log`, beside the program, says what it saw if something does not work.

## Building

.NET 8 SDK on Windows: `dotnet publish JGoWheel.csproj -c Release -o out`. One file, with .NET inside, so nothing else needs installing.

## Credits

See `CREDITS.md`. MIT licensed, see `LICENSE`.
