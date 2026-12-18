using NUnit.Framework;
#if !NKKINSOFT_RAW
using SQLitePCL;
#endif

namespace NkkinSqlite.Tests;

/// <summary>
/// Base class for tests providing common SQLite initialization
/// </summary>
[SetUpFixture]
public class TestBase
{
    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
#if !NKKINSOFT_RAW
        Batteries.Init();
#endif
    }
}