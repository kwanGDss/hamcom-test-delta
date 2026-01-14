# HWP Automation App

Local WPF app that automates Hancom HWP via COM and can optionally use OpenAI
to convert a prompt into a JSON action plan.

## Requirements

- Windows with Hancom HWP installed (COM automation required).
- .NET 9 SDK for building/running the WPF app.
- OpenAI API key only if you use "Send to OpenAI".

## Build and run

```
cd HwpAutomationApp
dotnet run
```

## App features

- Launch HWP: starts Hancom HWP automatically.
- Open Document: opens an existing .hwp/.hwpx file.
- Create + Fill Table: creates a 3x3 table and fills sample data.
- Send to OpenAI: sends the prompt and inserts the response into HWP.
- Drag & drop: drop a .hwp/.hwpx file onto the window to open it.
- Apply prompt after open: if checked, the prompt runs right after opening a file.

## Environment variables

```
$env:OPENAI_API_KEY="your_key"
```

Optional:

```
$env:OPENAI_MODEL="gpt-4.1-mini"
```

## Docs

Reference PDFs and extracted text are in `docs`.
