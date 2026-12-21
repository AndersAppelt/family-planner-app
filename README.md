# FamilyPlanner

FamilyPlanner helps a family keep track of everyday life: school messages, calendars and activities, gathered on the
family's own computer and available to the AI app they use.

This repository holds the app's releases for macOS and the source code of the latest one.

## What you need

- A Mac with Apple Silicon (M1 or later).
- The Terminal app, for the two install commands.

## Install

Download the latest release and unpack it into Applications:

```bash
curl -L -o ~/Downloads/Family-osx-Portable.zip https://github.com/AndersAppelt/family-planner-app/releases/latest/download/Family-osx-Portable.zip
```

```bash
ditto -x -k ~/Downloads/Family-osx-Portable.zip /Applications
```

Download with `curl`, not in a browser. The app isn't signed yet: macOS opens a file downloaded with `curl`, but
blocks one downloaded in a browser with "Apple could not verify". If you did use a browser, try to open **Family**
once, then click **Open Anyway** in **System Settings → Privacy & Security**. Don't use the release's
`Family-osx-Setup.pkg`: macOS blocks the unsigned installer.

## Start it

Open **Family** from Applications, Launchpad or Spotlight. It has no window and no Dock icon: it starts in the
background and opens its admin page in your browser at `http://127.0.0.1:7357/`. There you turn on the apps your
family uses and sign in to them. To stop it, click **Stop** at the top of the page. Nothing starts it at login, so open
it again after a restart.

Everything stays on your computer, in the folder `.family-planner` in your home folder.

## Update

When a newer version exists, the admin page says "Version X is available" with an **Update** button. Click it: the
app downloads the new version, replaces itself and starts again. Reload the page after a moment.

## Uninstall

Click **Stop** and move `/Applications/Family.app` to the Trash. Delete the `.family-planner` folder in your home
folder too only if you want the sign-ins and the family's data gone.

## Source code

`src/` and `tests/` hold the source of the latest release. Each release adds one commit with its source, named after
the version. Build and run the tests with the [.NET 11 SDK](https://dotnet.microsoft.com/download):

```bash
dotnet test FamilyPlanner.slnx
```

The code is under the MIT license: see `LICENSE`.
