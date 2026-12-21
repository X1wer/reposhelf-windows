// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Windows;
using RepoShelf.App.Localization;
using RepoShelf.Core.Apps;
using RepoShelf.Core.Install;

namespace RepoShelf.App;

/// <summary>The visible state of one app's installation, update or removal.</summary>
public sealed class OperationState : ObservableObject
{
    private bool _running;
    private double? _fraction;
    private string _text = string.Empty;
    private string? _result;
    private bool _resultIsError;
    private bool _resultIsBlock;

    public OperationState(string key) => Key = key;

    public string Key { get; }

    public bool IsRunning { get => _running; set => Set(ref _running, value); }

    /// <summary>0–1, or <c>null</c> for "working, no percentage".</summary>
    public double? Fraction { get => _fraction; set { Set(ref _fraction, value); Raise(nameof(IsIndeterminate)); Raise(nameof(Percent)); } }

    public bool IsIndeterminate => _fraction is null;

    public double Percent => (_fraction ?? 0) * 100;

    public string Text { get => _text; set => Set(ref _text, value); }

    public string? Result { get => _result; set { Set(ref _result, value); Raise(nameof(HasResult)); } }

    public bool HasResult => !string.IsNullOrEmpty(_result);

    public bool ResultIsError { get => _resultIsError; set => Set(ref _resultIsError, value); }

    public bool ResultIsBlock { get => _resultIsBlock; set => Set(ref _resultIsBlock, value); }
}

/// <summary>
/// Runs installations one after another and keeps their progress, so it stays visible on every page and while the
/// user moves around.
/// </summary>
public sealed class Operations
{
    private readonly Services _services;
    private readonly Func<IInstallUi> _ui;
    private readonly Dictionary<string, OperationState> _states = [];

    public Operations(Services services, Func<IInstallUi> ui)
    {
        _services = services;
        _ui = ui;
    }

    public ObservableCollection<OperationState> Running { get; } = [];

    public event EventHandler<string>? Finished;

    public OperationState StateFor(string key)
    {
        if (!_states.TryGetValue(key, out var s))
        {
            s = new OperationState(key);
            _states[key] = s;
        }
        return s;
    }

    public bool IsBusy(string key) => _states.TryGetValue(key, out var s) && s.IsRunning;

    public async Task<InstallOutcome> InstallAsync(InstallPlan plan)
    {
        var state = StateFor(plan.Key);
        if (state.IsRunning)
        {
            return new InstallOutcome.Cancelled();
        }
        Begin(state);
        var progress = new Progress<InstallProgress>(p =>
        {
            state.Fraction = p.Fraction;
            state.Text = PhaseText(p);
        });
        InstallOutcome outcome;
        try
        {
            outcome = await Task.Run(() => _services.Installer.InstallAsync(plan, _ui(), progress, CancellationToken.None));
        }
        finally
        {
            End(state);
        }
        state.Result = Describe(outcome, plan);
        state.ResultIsError = outcome is InstallOutcome.Failed or InstallOutcome.Blocked;
        state.ResultIsBlock = outcome is InstallOutcome.Blocked;
        Finished?.Invoke(this, plan.Key);
        return outcome;
    }

    public async Task<InstallOutcome> UninstallAsync(TrackedApp app, bool removeData)
    {
        var state = StateFor(app.Key);
        if (state.IsRunning)
        {
            return new InstallOutcome.Cancelled();
        }
        Begin(state);
        state.Text = Loc.Get("Phase_Uninstalling");
        InstallOutcome outcome;
        try
        {
            outcome = await Task.Run(() => _services.Installer.UninstallAsync(app, removeData, _ui(), CancellationToken.None));
        }
        finally
        {
            End(state);
        }
        state.Result = outcome switch
        {
            InstallOutcome.Success => Loc.Get("Result_Uninstalled"),
            InstallOutcome.Cancelled => Loc.Get("Result_Cancelled"),
            InstallOutcome.Failed f => Loc.F("Result_UninstallFailed", FailureText(f.Message)),
            _ => null,
        };
        state.ResultIsError = outcome is InstallOutcome.Failed;
        Finished?.Invoke(this, app.Key);
        return outcome;
    }

    private void Begin(OperationState state)
    {
        state.IsRunning = true;
        state.Result = null;
        state.ResultIsError = false;
        state.ResultIsBlock = false;
        state.Fraction = null;
        state.Text = Loc.Get("Phase_CheckingSource");
        Running.Add(state);
    }

    private void End(OperationState state)
    {
        state.IsRunning = false;
        Running.Remove(state);
    }

    public static string PhaseText(InstallProgress p) => p.Phase switch
    {
        InstallPhase.Downloading => Loc.F("Phase_Downloading", p.Fraction is double f ? f.ToString("P0", Loc.Instance.Culture) : string.Empty),
        InstallPhase.Verifying => Loc.Get("Phase_Verifying"),
        InstallPhase.Unpacking => Loc.Get("Phase_Unpacking"),
        InstallPhase.WaitingForApp => Loc.Get("Phase_WaitingForApp"),
        InstallPhase.WaitingForWindows => Loc.Get("Phase_WaitingForWindows"),
        InstallPhase.Installing => Loc.Get("Phase_Installing"),
        InstallPhase.Finishing => Loc.Get("Phase_Finishing"),
        _ => Loc.Get("Phase_CheckingSource"),
    };

    public static string Describe(InstallOutcome outcome, InstallPlan plan) => outcome switch
    {
        InstallOutcome.Success s => (plan.IsUpdate ? Loc.F("Result_Updated", s.App.Installed?.Version) : Loc.Get("Result_Installed"))
            + (s.RestartNeeded ? " " + Loc.Get("Result_RestartNeeded") : string.Empty),
        InstallOutcome.Cancelled => Loc.Get("Result_Cancelled"),
        InstallOutcome.Blocked b => BlockText(b.Reason, b.Detail),
        InstallOutcome.Failed f => Loc.F("Result_Failed", FailureText(f.Message)),
        _ => string.Empty,
    };

    public static string BlockText(WarningKind reason, string? detail) => reason switch
    {
        WarningKind.ChecksumMismatch => Loc.Get("Blocked_ChecksumMismatch"),
        WarningKind.RepositoryReplaced => Loc.Get("Blocked_RepositoryReplaced"),
        WarningKind.SignerChanged => Loc.Get("Blocked_SignerChanged"),
        WarningKind.SignatureBroken => Loc.Get("Blocked_SignatureBroken"),
        WarningKind.SignatureRemoved => Loc.Get("Blocked_SignatureRemoved"),
        WarningKind.CatalogSignerMismatch => Loc.Get("Blocked_CatalogSignerMismatch"),
        WarningKind.DamagedPackage => Loc.F("Blocked_DamagedPackage", detail),
        _ => Loc.Get("Blocked_Generic"),
    };

    public static string FailureText(string message) => message switch
    {
        "rate-limit" => Loc.Get("Result_RateLimit"),
        "app-still-running" => Loc.Get("Result_StillRunning"),
        _ => message,
    };
}

/// <summary>The in-app questions during an installation (never Windows message boxes).</summary>
public sealed class DialogInstallUi : IInstallUi
{
    private readonly ViewModels.MainViewModel _main;

    public DialogInstallUi(ViewModels.MainViewModel main) => _main = main;

    public Task<bool> ConfirmCloseAsync(string appName, CancellationToken ct) =>
        OnUi(() => _main.AskAsync(Loc.F("Confirm_Close_Title", appName), Loc.F("Confirm_Close_Text", appName), Loc.Get("Confirm_Close_Yes"), Loc.Get("Confirm_No")));

    public Task<bool> ConfirmAsync(ConfirmKind kind, string detail, CancellationToken ct) => kind switch
    {
        ConfirmKind.Downgrade => OnUi(() => _main.AskAsync(Loc.Get("Confirm_Downgrade_Title"), Loc.F("Confirm_Downgrade_Text", detail), Loc.Get("Confirm_Downgrade_Yes"), Loc.Get("Confirm_No"))),
        ConfirmKind.InstallerWizard => OnUi(() => _main.AskAsync(Loc.Get("Confirm_Wizard_Title"), Loc.Get("Confirm_Wizard_Text"), Loc.Get("Confirm_Wizard_Yes"), Loc.Get("Confirm_No"))),
        _ => OnUi(() => _main.AskAsync(Loc.Get("Confirm_ExistingFolder_Title"), Loc.F("Confirm_ExistingFolder_Text", detail), Loc.Get("Confirm_Continue"), Loc.Get("Confirm_No"))),
    };

    public void WindowsPromptComing(bool administrator)
    {
        // The progress text already says it; the window is brought forward so the prompt is not hidden behind it.
        Application.Current?.Dispatcher.BeginInvoke(() => _main.Activate?.Invoke());
    }

    private static Task<bool> OnUi(Func<Task<bool>> ask) => Application.Current.Dispatcher.Invoke(ask);
}

/// <summary>The background check never asks anything: whatever needs a question is left for the user.</summary>
public sealed class SilentInstallUi : IInstallUi
{
    public bool AllowsWindows => false;

    public Task<bool> ConfirmCloseAsync(string appName, CancellationToken ct) => Task.FromResult(false);

    public Task<bool> ConfirmAsync(ConfirmKind kind, string detail, CancellationToken ct) => Task.FromResult(false);

    public void WindowsPromptComing(bool administrator)
    {
    }
}
