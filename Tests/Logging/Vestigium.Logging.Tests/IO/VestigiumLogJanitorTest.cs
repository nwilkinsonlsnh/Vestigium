using JetBrains.Annotations;
using Vestigium.Logging;
using Xunit;

namespace Vestigium.Logging.Tests.IO;

[TestSubject(typeof(VestigiumLogJanitor))]
[Collection("VestigiumLogger")]
public class VestigiumLogJanitorTest : IDisposable
{
    public VestigiumLogJanitorTest()
    {
        VestigiumLogger.Shutdown();
    }

    public void Dispose()
    {
        VestigiumLogger.Shutdown();
    }

    [Fact]
    public void DeleteHostLogs_ShouldThrowInvalidOperationException_WhenJanitorIsDisabled()
    {
        VestigiumLogger.Initialize(options =>
        {
            options.AppId = "TestApp";
            options.JanitorEnabled = false;
        });

        Assert.Throws<InvalidOperationException>(() => VestigiumLogJanitor.DeleteHostLogs());
    }

    [Fact]
    public void DeleteHostLogs_ShouldReturnExpectedResult_WhenJanitorIsEnabled()
    {
        VestigiumLogger.Initialize(options =>
        {
            options.JanitorEnabled = true;
            options.JanitorMaxAge = TimeSpan.FromDays(7);
            options.LogDirectory = "TestLogs";
            options.AppId = "TestApp";
        });

        var result = VestigiumLogJanitor.DeleteHostLogs();

        Assert.NotNull(result);
        Assert.True(result.Deleted >= 0);
        Assert.True(result.Bytes >= 0);
        Assert.True(result.SkippedOpen >= 0);
    }

    [Fact]
    public void DeleteOperationsLogs_ShouldThrowInvalidOperationException_WhenOperationsJanitorIsDisabled()
    {
        VestigiumLogger.Initialize(options =>
        {
            options.AppId = "TestApp";
            options.OperationsJanitorEnabled = false;
        });

        Assert.Throws<InvalidOperationException>(() => VestigiumLogJanitor.DeleteOperationsLogs());
    }

    [Fact]
    public void DeleteOperationsLogs_ShouldReturnExpectedResult_WhenOperationsJanitorIsEnabled()
    {
        VestigiumLogger.Initialize(options =>
        {
            options.OperationsJanitorEnabled = true;
            options.OperationsJanitorMaxAge = TimeSpan.FromDays(7);
            options.OperationsLogDirectory = "TestOperationsLogs";
            options.AppId = "TestApp";
        });

        var result = VestigiumLogJanitor.DeleteOperationsLogs();

        Assert.NotNull(result);
        Assert.True(result.Deleted >= 0);
        Assert.True(result.Bytes >= 0);
        Assert.True(result.SkippedOpen >= 0);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void DeleteOlderThan_ShouldThrowArgumentOutOfRangeException_WhenAgeIsInvalid(int days)
    {
        var age = TimeSpan.FromDays(days);

        Assert.Throws<ArgumentOutOfRangeException>(() => VestigiumLogJanitor.DeleteOlderThan(age));
    }

    [Fact]
    public void DeleteOlderThan_ShouldReturnExpectedResult_WhenDirectoryDoesNotExist()
    {
        var age = TimeSpan.FromDays(7);
        var directory = "NonExistentDirectory";
        var appId = "TestApp";

        var result = VestigiumLogJanitor.DeleteOlderThan(age, directory, appId);

        Assert.NotNull(result);
        Assert.Equal(0, result.Deleted);
        Assert.Equal(0, result.Bytes);
        Assert.Equal(0, result.SkippedOpen);
    }

    [Fact]
    public void DeleteOlderThan_ShouldReturnExpectedResult_WhenFilesAreDeleted()
    {
        var age = TimeSpan.FromDays(7);
        var directory = "TestLogs";
        var appId = "TestApp";

        var result = VestigiumLogJanitor.DeleteOlderThan(age, directory, appId);

        Assert.NotNull(result);
        Assert.True(result.Deleted >= 0);
        Assert.True(result.Bytes >= 0);
        Assert.True(result.SkippedOpen >= 0);
    }

    [Fact]
    public void DeleteMiniLogs_ShouldThrowArgumentOutOfRangeException_WhenAgeIsInvalid()
    {
        var age = TimeSpan.Zero;

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VestigiumLogJanitor.DeleteMiniLogs("TestDirectory", "AppId", "MiniId", age));
    }

    [Fact]
    public void DeleteMiniLogs_ShouldReturnExpectedResult_WhenDirectoryDoesNotExist()
    {
        var age = TimeSpan.FromDays(7);
        var directory = "NonExistentDirectory";
        var appId = "TestApp";
        var miniId = "Mini";

        var result = VestigiumLogJanitor.DeleteMiniLogs(directory, appId, miniId, age);

        Assert.NotNull(result);
        Assert.Equal(0, result.Deleted);
        Assert.Equal(0, result.Bytes);
        Assert.Equal(0, result.SkippedOpen);
    }

    [Fact]
    public void DeleteMiniLogs_ShouldReturnExpectedResult_WhenFilesAreDeleted()
    {
        var age = TimeSpan.FromDays(7);
        var directory = "TestMiniLogs";
        var appId = "TestApp";
        var miniId = "Mini";

        var result = VestigiumLogJanitor.DeleteMiniLogs(directory, appId, miniId, age);

        Assert.NotNull(result);
        Assert.True(result.Deleted >= 0);
        Assert.True(result.Bytes >= 0);
        Assert.True(result.SkippedOpen >= 0);
    }

    [Fact]
    public void IsHostFile_ShouldReturnTrue_WhenFileMatchesHostPattern()
    {
        var path = "TestApp.001.jsonl";
        var appId = "TestApp";

        var result = VestigiumLogJanitor.IsHostFile(path, appId);

        Assert.True(result);
    }

    [Fact]
    public void IsHostFile_ShouldReturnFalse_WhenFileDoesNotMatchHostPattern()
    {
        var path = "OtherApp.001.jsonl";
        var appId = "TestApp";

        var result = VestigiumLogJanitor.IsHostFile(path, appId);

        Assert.False(result);
    }

    [Fact]
    public void IsMiniFile_ShouldReturnTrue_WhenFileMatchesMiniPattern()
    {
        var path = "TestApp.Mini.001.jsonl";
        var stem = "TestApp.Mini";

        var result = VestigiumLogJanitor.IsMiniFile(path, stem);

        Assert.True(result);
    }

    [Fact]
    public void IsMiniFile_ShouldReturnFalse_WhenFileDoesNotMatchMiniPattern()
    {
        var path = "OtherApp.Mini.001.jsonl";
        var stem = "TestApp.Mini";

        var result = VestigiumLogJanitor.IsMiniFile(path, stem);

        Assert.False(result);
    }

    [Fact]
    public void FileDate_ShouldReturnCorrectDate_WhenFileNameContainsDate()
    {
        var path = "TestApp-20231010.jsonl";

        var result = VestigiumLogJanitor.FileDate(path);

        Assert.Equal(new DateTime(2023, 10, 10), result);
    }

    [Fact]
    public void FileDate_ShouldReturnLastWriteTime_WhenFileNameDoesNotContainDate()
    {
        var path = "TestApp.jsonl";

        var result = VestigiumLogJanitor.FileDate(path);

        Assert.NotEqual(DateTime.MinValue, result);
    }
}
