# Sumo Logic Chat

A Windows desktop chat app (WinForms, .NET 8) that lets you investigate your Sumo Logic logs in plain English.
Ask a question, and an AI model searches Sumo Logic for you, reads the log lines, explains what happened and
cites the evidence with links that open the exact search in Sumo Logic.

> Example: *Scan for log "0d16dea0-e17c-4caa-a623-e099ab51c943" in last 30 days and tell me what is happening there.*

## Features

- **Free chat** with the AI of your choice: Anthropic Claude, OpenAI (ChatGPT) or Azure OpenAI (the Microsoft option).
- **Sumo Logic search** through the Search Job API. The model writes and runs the queries, refines them when needed,
  and follows related ids (correlation, trace, session) it discovers.
- **Clickable citations** such as `[S1-4]` open the exact search, with its time range, in the Sumo Logic UI.
- **Live activity panel** shows each step while a query runs (planning, search job, polling, downloading, analysis) with timers.
- **Chat history and sessions**: every chat is saved, with a new-chat button, rename, delete and export to Markdown.
- **Keys stay in Windows environment variables.** The Settings window stores only the *names* of the variables,
  never their values. Each provider and the Sumo connection has a **Test** button.

## Requirements

- Windows 10/11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (or a newer SDK; the project targets `net8.0-windows`)
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (already installed on most machines)
- A Sumo Logic account with an **access key** (Search Job API is available on Enterprise and trial accounts)
- An API key for at least one AI provider

## Setup

### 1. Create the environment variables

Add these as **User** environment variables (Windows Settings > System > About > Advanced system settings > Environment Variables),
then restart Visual Studio / the app so it picks them up. The names below are the defaults; any names work if you enter them in Settings.

| Purpose | Default variable name |
|---|---|
| Sumo Logic access ID | `Sumo_Logic_Access_ID` |
| Sumo Logic access key | `Sumo_Logic_Access_Key` |
| Anthropic (Claude) | `ANTHROPIC_API_KEY` |
| OpenAI | `OPENAI_API_KEY` |
| Azure OpenAI | `AZURE_OPENAI_API_KEY` |

Create the Sumo access key in Sumo Logic under **Administration > Security > Access Keys**. The key needs the
**Run Log Search** capability (see the [Search Job API docs](https://www.sumologic.com/help/docs/api/search-job/)).

### 2. Choose the right Sumo Logic endpoint

Sumo Logic does not redirect API clients to the right region, so the endpoint must match where your account lives.
Take the host you use to log in and replace `service.` with `api.`:

| Your login URL | API endpoint |
|---|---|
| `https://service.au.sumologic.com` | `https://api.au.sumologic.com` |
| `https://service.sumologic.com` | `https://api.sumologic.com` (US1) |
| `https://service.us2.sumologic.com` | `https://api.us2.sumologic.com` |
| `https://service.eu.sumologic.com` | `https://api.eu.sumologic.com` |

Other regions: `ca`, `ch`, `de`, `esc`, `jp`, `kr`, `fed`. You can also paste your normal Sumo URL into the endpoint box and the app converts it.
The default is AU. Details: [API authentication, endpoints and security](https://www.sumologic.com/help/docs/api/about-apis/getting-started/).

### 3. Run it

```powershell
dotnet run --project src\SumoLogicChat
```

or open `SumoLogicChat.slnx` in Visual Studio and press F5.

### 4. Configure and test

1. Click **Settings**.
2. **Sumo Logic** tab: enter the variable names and endpoint, then **Test Sumo Logic connection**.
3. **AI providers** tab: enter the variable name and model for each provider. **Load models** lists what your key can use. Then **Test connection**.
4. **Save**, pick the AI and model in the toolbar, and start chatting.

Microsoft Copilot has no public chat API, so the "Microsoft" option is **Azure OpenAI** (enter your endpoint and deployment name).

## How it works

1. You ask a question. The model gets one tool, `sumo_search` (query, time range, result limit, order).
2. The app creates a Sumo search job, polls until it finishes, downloads the messages, then deletes the job.
3. Results are trimmed to a size budget and sent back to the model, which analyses them and answers.
   Every returned message gets a reference such as `S2-5`, which the app turns into a link to that search.
4. The loop repeats (up to the "max search steps" setting) until the model has an answer.

Safeguards: chat output is rendered with HTML disabled, so log content cannot inject script into the view.
Search jobs are always deleted, 429 responses are retried, and regional redirects are followed and remembered.

## Where data is stored

| What | Location |
|---|---|
| Settings (variable names only) | `%APPDATA%\SumoLogicChat\settings.json` |
| Chat history | `%APPDATA%\SumoLogicChat\sessions\` |
| Error log (crashes and unexpected errors) | `%APPDATA%\SumoLogicChat\error.log` |
| WebView2 data | `%LOCALAPPDATA%\SumoLogicChat\WebView2` |

Chat history contains log excerpts returned by your searches, so treat that folder as sensitive.

## Troubleshooting

| Symptom | Fix |
|---|---|
| "Environment variable ... is not set" | Add it as a User variable, then restart the app (and Visual Studio) so it is re-read. |
| Sumo returns 401 | Wrong access ID/key, or the endpoint is for a different region. |
| Sumo returns 403 | The access key lacks the **Run Log Search** capability, or the account tier has no Search Job API. |
| Sumo returns 429 | Rate limit (4 requests per second, 200 active search jobs). The app retries; wait a moment. |
| OpenAI returns 429 "no credits" | The key is valid but the account has no credit. Add credit or use another provider. |
| Model not found | Use **Load models** in Settings to see the exact model names for your key. |
| Chat area is blank | Install the WebView2 Runtime. |
| Anything else | Check `%APPDATA%\SumoLogicChat\error.log`. |

## Project layout

```
src/SumoLogicChat
  Models/      settings and chat data types
  Services/    ChatAgent (agent loop), Sumo/SumoClient, Llm/* (OpenAI, Azure, Anthropic), SecretResolver, Stores
  UI/          MainForm, SettingsForm, ChatRenderer
```

## Notes

Sumo Logic also offers an [MCP server](https://www.sumologic.com/help/docs/dojo-ai/mcp-server/). It uses interactive
OAuth sign-in and is rate limited, so this app uses the Search Job API with access keys instead, which suits
unattended keys held in environment variables.
