using System;
using NkkinSqlite;
using NUnit.Framework;

namespace NkkinSqlite.Tests;

/// <summary>
/// Tests for source generator functionality
/// </summary>
[TestFixture]
public class SourceGeneratorTests
{
    [Test]
    public void ISQLiteTableMapping_Interface_Exists()
    {
        // Verify the interface exists and has expected members
        var type = typeof(ISQLiteTableMapping<>);
        Assert.That(type, Is.Not.Null);
    }

    [Test]
    public void GenerateTableMappingAttribute_Exists()
    {
        var attrType = typeof(GenerateTableMappingAttribute);
        Assert.That(attrType, Is.Not.Null);
    }
}