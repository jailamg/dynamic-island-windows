# Dynamic Island for Windows

An interactive "dynamic island" for the top of the Windows desktop: a small pill
that expands to show live activity and to chat with AI models.

Status: project set up, no app code yet.

## Planned stack

- C# / WPF, .NET 8, published as a single exe
- One common interface for AI providers, so models can be added or swapped
- API keys stored encrypted on the PC (Windows DPAPI), never in this repo
