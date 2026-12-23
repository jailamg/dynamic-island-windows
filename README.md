# Dynamic Island for Windows

A small black pill at the top centre of the screen. It shows the time, opens into an
AI chat, and tells you when an answer is ready.

## Use

1. Run `dist\DynamicIsland.exe` (no install needed).
2. Click the pill, open **Settings**, enter an API key for Claude and/or ChatGPT, and press **Load models** to test it.
   Or choose **Ollama**: it is free, needs no key, and runs on this PC. [Ollama](https://ollama.com/) must be installed with at least one model.
3. Press **Ctrl+Alt+D** (can be changed in Settings) or click the pill, type, and press Enter.

- Shift+Enter makes a new line. Esc, or clicking elsewhere, closes the island; an answer in progress carries on.
- You can switch between Claude, ChatGPT and Ollama in the middle of a chat. The new one sees the conversation so far.
- The pill hides while a game, video or presentation is full screen.
- Exit from the tray icon.

API keys: [Claude Console](https://platform.claude.com/) and [OpenAI Platform](https://platform.openai.com/api-keys).
They are encrypted with Windows DPAPI in `%APPDATA%\DynamicIsland\settings.json`. Chats are not saved to disk.

If a Claude safety check declines a message, Anthropic may answer it with another Claude model
(server-side fallback, on by default for the models that support it).

## Develop

C# / WPF, .NET 8. To add an AI service, implement `IChatProvider` in `src/DynamicIsland/Ai` and add it to `Providers`.

```powershell
dotnet run --project tests/FakeAi             # checks the AI connections against a local fake server
dotnet publish src/DynamicIsland -o dist      # builds the single exe
```

To try the app without keys, run `dotnet run --project tests/FakeAi -- serve`, set
`ISLAND_CLAUDE_URL=http://localhost:5599`, `ISLAND_OPENAI_URL=http://localhost:5599/v1`, `ISLAND_OLLAMA_URL=http://localhost:5599` and
`ISLAND_SETTINGS=<an empty folder>`, then run a debug build. The key `ok` works; see `tests/FakeAi/Program.cs` for others.

## Next

- v0.2: media controls, timer and Gemini
- v0.3: ask about selected text or a screenshot, file shelf
- Later: voice, side-by-side answers, calendar and prayer times
