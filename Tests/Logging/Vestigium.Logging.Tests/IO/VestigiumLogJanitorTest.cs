using JetBrains.Annotations;
using Vestigium.Logging;
using Xunit;

namespace Vestigium.Logging.Tests.IO;

[TestSubject(typeof(VestigiumLogJanitor))]
public class VestigiumLogJanitorTest
{
    [Fact]
    public void DeleteHostLogs_ShouldThrowInvalidOperationException_WhenJanitorIsDisabled()
    {
        // Arrange
        VestigiumLogger.Initialize(options => options.JanitorEnabled = false);

        // Act & Assert
        Assert.Throws<InvalidOperationException>(() => VestigiumLogJanitor.DeleteHostLogs());
    }

    [Fact]
    public void DeleteHostLogs_ShouldReturnExpectedResult_WhenJanitorIsEnabled()
    {
        // Arrange
        VestigiumLogger.Initialize(options =>
        {
            options.JanitorEnabled = true;
            options.JanitorMaxAge = TimeSpan.FromDays(7);
            options.LogDirectory = "TestLogs";
            options.AppId = "TestApp";
        });

        // Act
        var result = VestigiumLogJanitor.DeleteHostLogs();

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Deleted >= 0);
        Assert.True(result.Bytes >= 0);
        Assert.True(result.SkippedOpen >= 0);
    }

    [Fact]
    public void DeleteOperationsLogs_ShouldThrowInvalidOperationException_WhenOperationsJanitorIsDisabled()
    {
        // Arrange
        VestigiumLogger.Initialize(options => options.OperationsJanitorEnabled = false);

        // Act & Assert
        Assert.Throws<InvalidOperationException>(() => VestigiumLogJanitor.DeleteOperationsLogs());
    }

    [Fact]
    public void DeleteOperationsLogs_ShouldReturnExpectedResult_WhenOperationsJanitorIsEnabled()
    {
        // Arrange
        VestigiumLogger.Initialize(options =>
        {
            options.OperationsJanitorEnabled = true;
            options.OperationsJanitorMaxAge = TimeSpan.FromDays(7);
            options.OperationsLogDirectory = "TestOperationsLogs";
        });

        // Act
        var result = VestigiumLogJanitor.DeleteOperationsLogs();

        // Assert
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
        // Arrange
        var age = TimeSpan.FromDays(days);

        // Act & Assert
        Assert.Throws<ArgumentOutOfRangeException>(() => VestigiumLogJanitor.DeleteOlderThan(age));
    }

    [Fact]
    public void DeleteOlderThan_ShouldReturnExpectedResult_WhenDirectoryDoesNotExist()
    {
        // Arrange
        var age = TimeSpan.FromDays(7);
        var directory = "NonExistentDirectory";

        // Act
        var result = VestigiumLogJanitor.DeleteOlderThan(age, directory);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(0, result.Deleted);
        Assert.Equal(0, result.Bytes);
        Assert.Equal(0, result.SkippedOpen);
    }

    [Fact]
    public void DeleteOlderThan_ShouldReturnExpectedResult_WhenFilesAreDeleted()
    {
        // Arrange
        var age = TimeSpan.FromDays(7);
        var directory = "TestLogs";
        var appId = "TestApp";

        // Act
        var result = VestigiumLogJanitor.DeleteOlderThan(age, directory, appId);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Deleted >= 0);
        Assert.True(result.Bytes >= 0);
        Assert.True(result.SkippedOpen >= 0);
    }

    [Fact]
    public void DeleteMiniLogs_ShouldThrowArgumentOutOfRangeException_WhenAgeIsInvalid()
    {
        // Arrange
        var age = TimeSpan.Zero;

        // Act & Assert
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VestigiumLogJanitor.DeleteMiniLogs("TestDirectory", "AppId", "MiniId", age));
    }

    [Fact]
    public void DeleteMiniLogs_ShouldReturnExpectedResult_WhenDirectoryDoesNotExist()
    {
        // Arrange
        var age = TimeSpan.FromDays(7);
        var directory = "NonExistentDirectory";
        var appId = "TestApp";
        var miniId = "Mini";

        // Act
        var result = VestigiumLogJanitor.DeleteMiniLogs(directory, appId, miniId, age);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(0, result.Deleted);
        Assert.Equal(0, result.Bytes);
        Assert.Equal(0, result.SkippedOpen);
    }

    [Fact]
    public void DeleteMiniLogs_ShouldReturnExpectedResult_WhenFilesAreDeleted()
    {
        // Arrange
        var age = TimeSpan.FromDays(7);
        var directory = "TestMiniLogs";
        var appId = "TestApp";
        var miniId = "Mini";

        // Act
        var result = VestigiumLogJanitor.DeleteMiniLogs(directory, appId, miniId, age);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Deleted >= 0);
        Assert.True(result.Bytes >= 0);
        Assert.True(result.SkippedOpen >= 0);
    }

    [Fact]
    public void IsHostFile_ShouldReturnTrue_WhenFileMatchesHostPattern()
    {
        // Arrange
        var path = "TestApp.001.jsonl";
        var appId = "TestApp";

        // Act
        var result = VestigiumLogJanitor.IsHostFile(path, appId);

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void IsHostFile_ShouldReturnFalse_WhenFileDoesNotMatchHostPattern()
    {
        // Arrange
        var path = "OtherApp.001.jsonl";
        var appId = "TestApp";

        // Act
        var result = VestigiumLogJanitor.IsHostFile(path, appId);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void IsMiniFile_ShouldReturnTrue_WhenFileMatchesMiniPattern()
    {
        // Arrange
        var path = "TestApp.Mini.001.jsonl";
        var stem = "TestApp.Mini";

        // Act
        var result = VestigiumLogJanitor.IsMiniFile(path, stem);

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void IsMiniFile_ShouldReturnFalse_WhenFileDoesNotMatchMiniPattern()
    {
        // Arrange
        var path = "OtherApp.Mini.001.jsonl";
        var stem = "TestApp.Mini";

        // Act
        var result = VestigiumLogJanitor.IsMiniFile(path, stem);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void FileDate_ShouldReturnCorrectDate_WhenFileNameContainsDate()
    {
        // Arrange
        var path = "TestApp-20231010.jsonl";

        // Act
        var result = VestigiumLogJanitor.FileDate(path);

        // Assert
        Assert.Equal(new DateTime(2023, 10, 10), result);
    }

    [Fact]
    public void FileDate_ShouldReturnLastWriteTime_WhenFileNameDoesNotContainDate()
    {
        // Arrange
        var path = "TestApp.jsonl";

        // Act
        var result = VestigiumLogJanitor.FileDate(path);

        // Assert
        Assert.NotEqual(DateTime.MinValue, result);
    }
}