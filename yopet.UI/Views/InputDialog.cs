﻿using Avalonia.Controls;

namespace yopet.Views;

/// <summary>
/// Pet 气泡输入框。界面在 <see cref="InputDialogView"/>（XAML），
/// 这里只负责组装 ViewModel、挂到宿主弹窗、返回结果。
/// </summary>
public static class InputDialog
{
    public static async Task<string?> ShowAsync(Window owner, string title,
        string placeholder, string? initialValue = null)
    {
        var view = new InputDialogView(new InputDialogViewModel
        {
            Title = title,
            Placeholder = placeholder,
            Value = initialValue ?? "",
        });

        var popup = PetWindow.ShowDialogOn(owner, view);
        popup.Closed += (_, _) => view.Cancel();

        try { return await view.Result; }
        finally { popup.Close(); }
    }
}
