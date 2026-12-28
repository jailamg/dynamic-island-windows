<img src="docs/icon.png" width="96" alt="">

# Dynamic Island for Windows

A small pill at the top centre of the screen. It shows the time, the song that is playing, a running timer and your next event.
Point at it for a quick look, or click it to open Home, Chat, Calendar, Timer and Files.

Chat works with Claude, ChatGPT and Gemini using your own API key, or with Ollama on your PC for free.

Developed by [jailamg](https://github.com/jailamg). This is an independent project. It is not made or endorsed by Apple, Microsoft, Anthropic, OpenAI, Google or Ollama.

![The island open on Home, with music, the next event, a timer, files and a question box](docs/home.png)

## Screenshots

The bar while closed, and what you see when you point at it:

![The closed bar with a song title, and the quick look below it](docs/hover.png)

Chat with the AI you choose, and your calendar:

![A short answer in Chat, and the Calendar view](docs/chat-calendar.png)

Choose the colour, shape and finish:

![Home in blue, white, purple and orange](docs/looks.png)

## Use

1. Download `DynamicIsland.exe` from **Releases** and run it. Nothing needs to be installed. It needs 64-bit Windows 10 (1809) or later.
   The file is not signed, so Windows may warn you the first time. You can compare its SHA-256 with the one on the release page.
2. Click the pill, open **Settings**, enter an API key for Claude, ChatGPT and/or Gemini, and press **Connect**, which also tests it.
   Gemini has a free tier (Google may use what you send on it to improve its products).
   Or choose **Ollama**: it is free, needs no key, and runs on this PC. [Ollama](https://ollama.com/) must be installed with at least one model.
3. Press **Ctrl+Alt+D** (can be changed in Settings) or click the pill, type, and press Enter.

- Whatever view is open, just type to ask. The button left of the question chooses which AI answers.
- Shift+Enter makes a new line, Ctrl+Tab goes to the next view, Ctrl+N starts a new chat. Esc, or clicking elsewhere, closes the island; an answer in progress carries on.
- You can switch between Claude, ChatGPT, Gemini and Ollama in the middle of a chat. The new one sees the conversation so far.
- **Two answers side by side:** press the AI button and choose a second AI under "Side by side with". Both get the same question, text, picture or file,
  and answer at the same time. Each goes on from its own answers. Choose **Off** for one answer again.
- **Look:** in Settings, choose a colour (or your own), a shape (Pill, Notch or Block) and a finish (Solid, Gradient or See-through).
  The bar changes as you choose, and text and icons adapt so they stay easy to read.
- **Start with Windows:** turn it on in Settings, General. It is off until you do.
- **Updates:** the app looks for a new version on GitHub once a day and tells you once. It is installed only when you click **Update** in Settings, General,
  where you can also turn the daily look off. Versions before 1.1 cannot do this, so download the new one yourself that time.
- **Selected text:** select text in any app and press **Ctrl+Alt+S**, then choose Summarize, Translate, Fix writing or Explain, or type a question.
  The island asks the app to copy (Ctrl+Insert) and then puts your clipboard back; Windows clipboard history, if on, may keep the text.
- **Screenshot:** press **Ctrl+Alt+A** or the camera button and drag around part of the screen. The picture is sent only when you press Send or an action.
- Text and pictures go to the AI service you have chosen. With a local Ollama model they stay on this PC.
- **Calendar:** add a private iCal link in Settings (Google: "Secret address in iCal format"). The island shows the next event, reminds you before it starts,
  has a **Join** button for Meet, Zoom, Teams and Webex, and **My day**, **This week** and **Free time** let the AI look at your next 14 days. It can read the calendar but not change it.
- **Files:** drop files on the pill to keep them at hand, then drag them out to copy them somewhere, or press **Ask AI** to have the AI read one.
  It reads text, PDF, Word, PowerPoint and pictures. The shelf only remembers where files are, and is emptied when the app closes.
- **Music:** previous, play/pause and next work for any app that reports to Windows, such as Spotify or YouTube in a browser.
- **Timer:** choose a length, drag around the ring, or type the minutes. An alarm sounds for up to 20 seconds, or until you open the island.
- The pill hides while a game, video or presentation is full screen.
- Exit from the tray icon.

API keys: [Claude Console](https://platform.claude.com/), [Google AI Studio](https://aistudio.google.com/api-keys) and [OpenAI Platform](https://platform.openai.com/api-keys).
They are encrypted with Windows DPAPI in `%APPDATA%\DynamicIsland\settings.json`. Chats are not saved to disk.

If a Claude safety check declines a message, Anthropic may answer it with another Claude model
(server-side fallback, on by default for the models that support it).

## Develop

C# / WPF, .NET 10. To add an AI service, implement `IChatProvider` in `src/DynamicIsland/Ai` and add it to `Providers`.

```powershell
dotnet run --project tests/FakeAi             # checks the AI connections against a local fake server
dotnet run --project tests/FakeAi -- player   # plays two silent tracks, to try the media controls
dotnet run --project tests/FakeAi -- media    # checks the media controls on those tracks
dotnet run --project tests/FakeAi -- drop     # checks the hover animation (add a .png name to draw it)
dotnet run --project tests/FakeAi -- update <older exe> <newer exe> <empty folder>   # a whole update, with two Debug builds
./publish.ps1                                 # builds the single exe into dist (exit the app first)
```

To try the app without keys, run `dotnet run --project tests/FakeAi -- serve`, set
`ISLAND_CLAUDE_URL=http://localhost:5599`, `ISLAND_OPENAI_URL=http://localhost:5599/v1`, `ISLAND_GEMINI_URL=http://localhost:5599/gemini`, `ISLAND_OLLAMA_URL=http://localhost:5599` and
`ISLAND_SETTINGS=<an empty folder>`, then run a debug build. The key `ok` works; see `tests/FakeAi/Program.cs` for others.

`tools/release.ps1 -Notes "What is new"` signs and publishes the version in `DynamicIsland.csproj`; `-Try` does everything but publish.

## Next

- Excel files in the shelf
- Later: voice, prayer times

## Security

- API keys and calendar links are encrypted for your Windows account (DPAPI) and never leave the PC except to their own service, over HTTPS.
  A redirect is never followed with a key, and other programs' `ANTHROPIC_` settings are ignored. Ollama is only reached on this PC, never through a proxy.
- The AI can only answer. It cannot run programs, open files or change anything, so harmful text in a file or calendar cannot make it do so.
- Calendars and files are treated as harmful until read: size, time and repeat limits, no external XML, and Join opens known meeting services only.
- Updates come from the releases of this repository and are signed with a key that is not on GitHub. One that is unsigned, changed, older or for another app is refused.
  Looking for one sends nothing about you; GitHub sees your IP address, as with any download.
- What this cannot stop: a program already running under your Windows account can read what you can read. Set a spending limit on each API key.
- `dotnet run --project tests/FakeAi -- attack` tries these attacks with made-up keys. Run it after every change to connections, calendar or files.
- After changing a package, run `dotnet restore` and commit `packages.lock.json`; `publish.ps1` refuses packages that differ from it.

## Licence

Copyright (C) 2026 jailamg

This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License
as published by the Free Software Foundation, version 3. It comes without any warranty. See [LICENSE](LICENSE).

Additional permission under GNU GPL version 3 section 7: you may combine this program with the Microsoft .NET runtime and the
Microsoft libraries that are distributed with it (such as WPF, Windows Forms, the Visual C++ runtime and the DirectX shader compiler), and convey the
resulting work, even where parts of them are not covered by a licence that is compatible with the GNU GPL.

The exe also contains the work of others, listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
