// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Tests.TestUtilities;
using Xunit.Sdk;
using Xunit.v3;

[assembly: TestCollectionOrderer(typeof(TestCollectionNameOrderer))]

namespace SixLabors.ImageSharp.Tests.TestUtilities;

/// <summary>
/// Orders test collections by display name, so that every machine starts the collections in the same order.
/// </summary>
/// <remarks>
/// The xUnit default orderer sorts by the collection unique ID. That ID is a hash that includes the full assembly path, so the
/// order changes with the checkout path and is different on each CI runner. On the macOS runner, JxlEncoderTests started at
/// position 593 of 666 and ran alone for 628 s after all other collections had completed. The display name contains only the
/// collection type name, so this order is the same on every machine.
/// </remarks>
public sealed class TestCollectionNameOrderer : ITestCollectionOrderer
{
    /// <inheritdoc/>
    public IReadOnlyCollection<TTestCollection> OrderTestCollections<TTestCollection>(IReadOnlyCollection<TTestCollection> testCollections)
        where TTestCollection : ITestCollection
    {
        List<TTestCollection> result = [.. testCollections];
        result.Sort(static (x, y) => string.CompareOrdinal(x.TestCollectionDisplayName, y.TestCollectionDisplayName));
        return result;
    }
}
