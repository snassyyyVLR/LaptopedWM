using Xunit;

// Some tests redirect the process-global Log path (Log.ConfigureForTests); running test classes
// in parallel lets unrelated logging calls land in those temp files. The suite is ~1 second, so
// serializing it is cheaper than making every static seam thread-local.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
