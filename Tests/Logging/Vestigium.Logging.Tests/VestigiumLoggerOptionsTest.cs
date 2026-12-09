using JetBrains.Annotations;
using System;
using Xunit;

namespace Vestigium.Logging.Tests;

[TestSubject(typeof(VestigiumLoggerOptions))]
public class VestigiumLoggerOptionsTest
{
    [Fact]
    public void Constructor_ShouldInitializeWithDefaults()
    {
        var options = new VestigiumLoggerOptions();

        Assert.Equal("Vestigium", options.AppId);
        Assert.Null(options.LogDirectory);
        Assert.Equal(20L * 1024 * 1024, options.FileSizeLimitBytes);
        Assert.Equal(TimeSpan.FromDays(14), options.RetainedFileTimeLimit);
        Assert.Equal(90, options.RetainedFileCountLimit);
        Assert.Equal(5, options.FloodThresholdCount);
        Assert.Equal(TimeSpan.FromMilliseconds(30_000), options.FloodWindow);
        Assert.Equal(FloodTracker.DefaultIdentityCap, options.FloodIdentityCap);
        Assert.Equal(10, options.DiskFreePercentThreshold);
        Assert.Equal(5L * 1024 * 1024 * 1024, options.DiskFreeBytesFloor);
        Assert.True(options.DiskBytesFloorEnabled);
        Assert.Equal(TimeSpan.FromSeconds(30), options.DiskPollInterval);
        Assert.Equal(10_000, options.SubscriberChannelCapacity);
        Assert.Equal(TimeSpan.FromMilliseconds(100), options.UiBatchInterval);
        Assert.Equal(50, options.UiBatchSize);
        Assert.Equal(TimeSpan.FromSeconds(5), options.FlushTimeout);
        Assert.Equal(VestigiumLogLevel.Information, options.MinimumDiskLevel);
        Assert.Equal(10_000, options.DiskQueueCapacity);
        Assert.Equal(200, options.RecentJsonLineCap);
        Assert.Equal(1_000, options.LogReadMaxLines);
        Assert.Equal(VestigiumExceptionDetail.Full, options.ExceptionDetail);
        Assert.Equal(8_192, options.ExceptionMaxChars);
        Assert.NotNull(options.Taxonomy);
        Assert.Null(options.EventCatalogPath);
        Assert.True(options.OperationsLogEnabled);
        Assert.Null(options.OperationsLogDirectory);
        Assert.False(options.ArchiveEnabled);
        Assert.Null(options.ArchiveDirectory);
        Assert.False(options.OperationsArchiveEnabled);
        Assert.Null(options.OperationsArchiveDirectory);
        Assert.False(options.JanitorEnabled);
        Assert.Null(options.JanitorMaxAge);
        Assert.False(options.OperationsJanitorEnabled);
        Assert.Null(options.OperationsJanitorMaxAge);
        Assert.False(options.LogSealEnabled);
        Assert.Null(options.LogSealKeyPath);
        Assert.Null(options.LogSealKeyId);
        Assert.Empty(options.CustomEvents);
    }

    [Fact]
    public void ResolveLogDirectory_ShouldReturnCorrectPath()
    {
        var options = new VestigiumLoggerOptions();

        var expectedPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Vestigium", "Logging", "Vestigium");

        Assert.Equal(expectedPath, options.ResolveLogDirectory());
    }

    [Fact]
    public void ResolveOperationsLogDirectory_ShouldReturnCorrectPath()
    {
        var options = new VestigiumLoggerOptions();

        var expectedPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Vestigium", "Logging");

        Assert.Equal(expectedPath, options.ResolveOperationsLogDirectory());
    }

    [Fact]
    public void ResolveArchiveDirectory_ShouldThrowIfArchiveDirectoryIsNullOrEmpty()
    {
        var options = new VestigiumLoggerOptions();

        Assert.Throws<InvalidOperationException>(() => options.ResolveArchiveDirectory());
    }

    [Fact]
    public void ResolveOperationsArchiveDirectory_ShouldThrowIfOperationsArchiveDirectoryIsNullOrEmpty()
    {
        var options = new VestigiumLoggerOptions();

        Assert.Throws<InvalidOperationException>(() => options.ResolveOperationsArchiveDirectory());
    }

    [Fact]
    public void ValidateArchiveOptions_ShouldThrowForInvalidConfigurations()
    {
        var options = new VestigiumLoggerOptions
        {
            ArchiveEnabled = true,
            OperationsArchiveEnabled = true,
            JanitorEnabled = true,
            OperationsJanitorEnabled = true
        };

        Assert.Throws<ArgumentException>(() => options.ValidateArchiveOptions());

        options.ArchiveDirectory = "ValidPath";
        options.OperationsArchiveDirectory = "ValidPath";
        options.JanitorMaxAge = TimeSpan.FromDays(1);
        options.OperationsJanitorMaxAge = TimeSpan.FromDays(1);

        var exception = Record.Exception(() => options.ValidateArchiveOptions());
        Assert.Null(exception);
    }

    [Fact]
    public void RegisterEvent_ShouldAddCustomEvent()
    {
        var options = new VestigiumLoggerOptions();

        var eventDefinition = options.RegisterEvent(
            "TestEvent", "Test.FullName", "TestCategory", "TestSubcategory", 10001, "Error", "Test Description");

        Assert.NotNull(eventDefinition);
        Assert.Single(options.CustomEvents);
        Assert.Equal("TestEvent", options.CustomEvents[0].EventName);
    }

    [Fact]
    public void RegisterTaxonomy_ShouldThrowIfSourceIsNull()
    {
        var options = new VestigiumLoggerOptions();

        Assert.Throws<ArgumentNullException>(() => options.RegisterTaxonomy(null!));
    }

    [Fact]
    public void RegisterTaxonomy_ShouldRegisterCategoriesAndSubcategories()
    {
        var options = new VestigiumLoggerOptions();
        var taxonomy = new VestigiumTaxonomy();
        taxonomy.Register("Category1", "Sub1", "Sub2");

        options.RegisterTaxonomy(taxonomy);

        Assert.True(options.Taxonomy.IsCategoryRegistered("Category1"));
        Assert.True(options.Taxonomy.IsSubcategoryRegistered("Category1", "Sub1"));
        Assert.True(options.Taxonomy.IsSubcategoryRegistered("Category1", "Sub2"));
    }
}