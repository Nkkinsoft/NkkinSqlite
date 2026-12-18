//
// Copyright (c) 2024 Nkkin
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.

namespace NkkinSqlite;

/// <summary>
/// Event arguments for table change notifications.
/// </summary>
public sealed class NotifyTableChangedEventArgs : EventArgs
{
    /// <summary>
    /// Gets the table that changed.
    /// </summary>
    public TableMapping Table { get; }

    /// <summary>
    /// Gets the action that triggered the change.
    /// </summary>
    public NotifyTableChangedAction Action { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="NotifyTableChangedEventArgs"/> class.
    /// </summary>
    /// <param name="table">The table that changed.</param>
    /// <param name="action">The action that triggered the change.</param>
    public NotifyTableChangedEventArgs(TableMapping table, NotifyTableChangedAction action)
    {
        Table = table;
        Action = action;
    }
}