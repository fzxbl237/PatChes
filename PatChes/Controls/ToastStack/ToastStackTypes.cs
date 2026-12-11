// Adapted from TKCode.Arc's Messages/ToastStack.
// Copyright (c) 2026 TKCode.Arc contributors
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using System;
using System.Threading;

namespace PatChes.Controls.Arc;

/// <summary>Type of an app-wide toast: picks the icon, its color and the spoken prefix.</summary>
public enum ToastKind
{
    Success,
    Info,
    Warning,
    Error,
    Loading
}

/// <summary>Where a <see cref="ToastStack"/> hangs its toasts.</summary>
public enum ToastStackPosition
{
    TopCenter,
    TopRight,
    TopLeft,
    BottomRight,
    BottomCenter,
    BottomLeft
}

/// <summary>
/// A button on a toast (View, Undo, Retry). Running it closes the toast afterwards unless the callback updates the
/// toast, so an Undo can morph the toast into its result.
/// </summary>
public sealed class ToastAction
{
    public ToastAction(string label, Action<string> invoke)
    {
        Label = label ?? throw new ArgumentNullException(nameof(label));
        Invoke = invoke ?? throw new ArgumentNullException(nameof(invoke));
    }

    public ToastAction(string label, Action invoke)
        : this(label, _ => invoke())
    {
    }

    public string Label { get; }

    public Action<string> Invoke { get; }
}

/// <summary>What to show in a new toast (<see cref="IToastService.Show"/>).</summary>
public sealed class ToastOptions
{
    public string? Id { get; init; }
    public ToastKind Kind { get; init; } = ToastKind.Info;
    public required string Title { get; init; }
    public string? Description { get; init; }
    public ToastAction? Action { get; init; }
    public TimeSpan? Duration { get; init; }
    public Action? OnClose { get; init; }
}

/// <summary>A change to a shown toast (<see cref="IToastService.Update"/>). Null members stay as they are.</summary>
public sealed class ToastUpdate
{
    public ToastKind? Kind { get; init; }
    public string? Title { get; init; }
    public string? Description { get; init; }
    public ToastAction? Action { get; init; }
    public bool RemoveAction { get; init; }
    public bool RemoveDescription { get; init; }
    public TimeSpan? Duration { get; init; }
    public Action? OnClose { get; init; }
}

/// <summary>Shows, updates and dismisses app-wide toasts.</summary>
public interface IToastService
{
    string Show(ToastOptions options);
    void Update(string id, ToastUpdate update);
    void Dismiss(string? id = null);
    int Count { get; }
}
