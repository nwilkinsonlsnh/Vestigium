using Xunit;

namespace Vestigium.Logging.Tests;

/// <summary>
/// VestigiumLogger is a process-wide singleton. Tests that call Initialize must not run in parallel
/// with each other or with any other test that touches the host.
/// </summary>
[CollectionDefinition("VestigiumLogger", DisableParallelization = true)]
public sealed class VestigiumLoggerCollection;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
