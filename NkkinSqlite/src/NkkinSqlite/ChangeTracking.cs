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

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace NkkinSqlite;

/// <summary>
/// Provides change tracking capabilities for entities.
/// </summary>
public interface IChangeTrackable
{
    /// <summary>
    /// Gets whether the entity has pending changes.
    /// </summary>
    bool HasChanges { get; }

    /// <summary>
    /// Gets the original values before changes.
    /// </summary>
    IReadOnlyDictionary<string, object?> OriginalValues { get; }

    /// <summary>
    /// Gets the current values.
    /// </summary>
    IReadOnlyDictionary<string, object?> CurrentValues { get; }

    /// <summary>
    /// Accepts all changes (commits them).
    /// </summary>
    void AcceptChanges();

    /// <summary>
    /// Rejects all changes (reverts to original values).
    /// </summary>
    void RejectChanges();

    /// <summary>
    /// Gets the names of properties that have changed.
    /// </summary>
    IEnumerable<string> GetChangedProperties();
}

/// <summary>
/// Provides change tracking for entities using a wrapper approach.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
public sealed class ChangeTracker<T> : IChangeTrackable where T : new()
{
    private readonly T _entity;
    private readonly Dictionary<string, object?> _originalValues = new();
    private readonly Dictionary<string, object?> _currentValues = new();
    private readonly TableMapping _mapping;

    public ChangeTracker(T entity, SQLiteConnection connection, CreateFlags createFlags = CreateFlags.None)
    {
        _entity = entity ?? throw new ArgumentNullException(nameof(entity));
        var mapping = connection.GetMapping<T>();
        _mapping = mapping;

        // Capture original values
        foreach (var column in mapping.Columns)
        {
            var value = column.GetValue(entity);
            _originalValues[column.PropertyName] = value;
            _currentValues[column.PropertyName] = value;
        }
    }

    /// <summary>
    /// Gets the current value of a property.
    /// </summary>
    public object? this[string propertyName]
    {
        get => _currentValues.TryGetValue(propertyName, out var value) ? value : null;
        set
        {
            if (_currentValues.ContainsKey(propertyName))
                _currentValues[propertyName] = value;
        }
    }

    /// <summary>
    /// Gets the original value of a property.
    /// </summary>
    public object? GetOriginalValue(string propertyName)
    {
        return _originalValues.TryGetValue(propertyName, out var value) ? value : null;
    }

    /// <summary>
    /// Checks if a property has changed.
    /// </summary>
    public bool IsChanged(string propertyName)
    {
        return _originalValues.TryGetValue(propertyName, out var original) &&
               !Equals(original, _currentValues.GetValueOrDefault(propertyName));
    }

    public bool HasChanges => _originalValues.Any(kvp => !Equals(kvp.Value, _currentValues.GetValueOrDefault(kvp.Key)));

    public IReadOnlyDictionary<string, object?> OriginalValues => _originalValues.ToImmutableDictionary();

    public IReadOnlyDictionary<string, object?> CurrentValues => _currentValues.ToImmutableDictionary();

    public void AcceptChanges()
    {
        foreach (var kvp in _currentValues)
        {
            _originalValues[kvp.Key] = kvp.Value;
        }
    }

    public void RejectChanges()
    {
        foreach (var kvp in _originalValues)
        {
            _currentValues[kvp.Key] = kvp.Value;
        }
    }

    public IEnumerable<string> GetChangedProperties()
    {
        return _originalValues
            .Where(kvp => !Equals(kvp.Value, _currentValues.GetValueOrDefault(kvp.Key)))
            .Select(kvp => kvp.Key);
    }

    /// <summary>
    /// Gets the changes as a dictionary of property name to (old, new) values.
    /// </summary>
    public IEnumerable<(string PropertyName, object? OldValue, object? NewValue)> GetChanges()
    {
        return _originalValues
            .Where(kvp => !Equals(kvp.Value, _currentValues.GetValueOrDefault(kvp.Key)))
            .Select(kvp => (kvp.Key, kvp.Value, _currentValues[kvp.Key]));
    }

    /// <summary>
    /// Updates the entity with current values.
    /// </summary>
    public void ApplyToEntity()
    {
        foreach (var kvp in _currentValues)
        {
            var column = _mapping.FindColumnWithPropertyName(kvp.Key);
            column?.SetValue(_entity!, kvp.Value);
        }
    }

    /// <summary>
    /// Creates a new entity with the current values.
    /// </summary>
    public T CreateEntity()
    {
        var entity = new T();
        foreach (var kvp in _currentValues)
        {
            var column = _mapping.FindColumnWithPropertyName(kvp.Key);
            column?.SetValue(entity!, kvp.Value);
        }
        return entity;
    }
}

/// <summary>
/// Extension methods for change tracking on SQLiteConnection.
/// </summary>
public static class ChangeTrackingExtensions
{
    /// <summary>
    /// Creates a change tracker for an entity.
    /// </summary>
    public static ChangeTracker<T> CreateChangeTracker<T>(this SQLiteConnection connection, T entity, CreateFlags createFlags = CreateFlags.None)
        where T : new()
    {
        return new ChangeTracker<T>(entity, connection, createFlags);
    }

    /// <summary>
    /// Attaches an entity and begins tracking changes.
    /// </summary>
    public static ChangeTracker<T> Attach<T>(this SQLiteConnection connection, T entity, CreateFlags createFlags = CreateFlags.None)
        where T : new()
    {
        return new ChangeTracker<T>(entity, connection, createFlags);
    }

    /// <summary>
    /// Gets the change tracker for an entity if it exists.
    /// </summary>
    public static ChangeTracker<T>? GetChangeTracker<T>(this SQLiteConnection connection, T entity)
        where T : new()
    {
        // This would require a dictionary to track trackers - simplified for now
        return new ChangeTracker<T>(entity, connection);
    }
}

/// <summary>
/// Lightweight change tracker for POCOs without connection.
/// </summary>
public sealed class SimpleChangeTracker<[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties)] T> : IChangeTrackable where T : new()
{
    private readonly T _entity;
    private readonly Dictionary<string, object?> _originalValues = new();
    private readonly Dictionary<string, object?> _currentValues = new();

    public SimpleChangeTracker(T entity)
    {
        _entity = entity ?? throw new ArgumentNullException(nameof(entity));
        var type = typeof(T);

        foreach (var prop in type.GetProperties())
        {
            if (prop.CanRead && prop.CanWrite)
            {
                var value = prop.GetValue(entity);
                _originalValues[prop.Name] = value;
                _currentValues[prop.Name] = value;
            }
        }
    }

    public bool HasChanges => _originalValues.Any(kvp => !Equals(kvp.Value, _currentValues.GetValueOrDefault(kvp.Key)));

    public IReadOnlyDictionary<string, object?> OriginalValues => _originalValues.ToImmutableDictionary();

    public IReadOnlyDictionary<string, object?> CurrentValues => _currentValues.ToImmutableDictionary();

    public object? this[string propertyName]
    {
        get => _currentValues.TryGetValue(propertyName, out var value) ? value : null;
        set
        {
            if (_currentValues.ContainsKey(propertyName))
                _currentValues[propertyName] = value;
        }
    }

    public bool IsChanged(string propertyName)
    {
        return _originalValues.TryGetValue(propertyName, out var original) &&
               !Equals(original, _currentValues.GetValueOrDefault(propertyName));
    }

    public void AcceptChanges()
    {
        foreach (var kvp in _currentValues)
        {
            _originalValues[kvp.Key] = kvp.Value;
        }
    }

    public void RejectChanges()
    {
        foreach (var kvp in _originalValues)
        {
            _currentValues[kvp.Key] = kvp.Value;
        }
    }

    public IEnumerable<string> GetChangedProperties()
    {
        return _originalValues
            .Where(kvp => !Equals(kvp.Value, _currentValues.GetValueOrDefault(kvp.Key)))
            .Select(kvp => kvp.Key);
    }

    public IEnumerable<(string PropertyName, object? OldValue, object? NewValue)> GetChanges()
    {
        return _originalValues
            .Where(kvp => !Equals(kvp.Value, _currentValues.GetValueOrDefault(kvp.Key)))
            .Select(kvp => (kvp.Key, kvp.Value, _currentValues[kvp.Key]));
    }

    public void ApplyToEntity()
    {
        var type = typeof(T);
        foreach (var kvp in _currentValues)
        {
            var prop = type.GetProperty(kvp.Key);
            prop?.SetValue(_entity!, kvp.Value);
        }
    }

    public T CreateEntity()
    {
        var entity = new T();
        var type = typeof(T);
        foreach (var kvp in _currentValues)
        {
            var prop = type.GetProperty(kvp.Key);
            prop?.SetValue(entity, kvp.Value);
        }
        return entity;
    }
}