﻿using Avalonia.Controls;
using yopet.Sdk;

namespace yopet.Views;

/// <summary>
/// Pet 气泡确认框。界面在 <see cref="ConfirmDialogView"/>（XAML），这里只负责
/// 拼文案、挂到宿主弹窗上、把结果交回调用方。
/// </summary>
public static class ConfirmDialog
{
    public static async Task<bool> ShowAsync(Window owner, string title, string text)
    {
        var view = new ConfirmDialogView(new ConfirmDialogViewModel
        {
            Title = title,
            Description = text,
            ConfirmText = Localization.T("Localization.Dialogs.Confirm"),
            CancelText = Localization.T("Localization.Dialogs.Cancel"),
        });

        var popup = PetWindow.ShowDialogOn(owner, view);
        popup.Closed += (_, _) => view.Cancel();

        try { return await view.Result; }
        finally { popup.Close(); }
    }
}
