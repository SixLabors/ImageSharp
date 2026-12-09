// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace Microsoft.DotNet.XUnitExtensions;

internal class ConditionalDiscovererException : Exception
{
    public ConditionalDiscovererException(string message)
        : base(message)
    {
    }
}
