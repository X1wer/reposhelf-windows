// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using RepoShelf.App.ViewModels;

namespace RepoShelf.App.Views;

public partial class MainWindow : Window
{
    private static readonly IntPtr HwndBottom = new(1);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    /// <summary>Puts the window behind all other windows without activating it (automated UI tests only).</summary>
    public static void SendToBottom(Window window) =>
        SetWindowPos(new WindowInteropHelper(window).Handle, HwndBottom, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // NOSIZE | NOMOVE | NOACTIVATE

    private readonly MainViewModel _vm;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        vm.Activate = () =>
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            Activate();
        };
        ApplyText();
        vm.Services.Settings.Changed += (_, _) => Dispatcher.BeginInvoke(ApplyText);
        vm.PropertyChanged += OnViewModelChanged;
    }

    private void ApplyText() => Appearance.ApplyText(Root, this, _vm.Services.Settings.Current);

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Content))
        {
            PageScroll.ScrollToTop();
        }
        else if (e.PropertyName == nameof(MainViewModel.HasDialog) && _vm.HasDialog)
        {
            Dispatcher.BeginInvoke(() => DialogYes.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        }
    }
}
