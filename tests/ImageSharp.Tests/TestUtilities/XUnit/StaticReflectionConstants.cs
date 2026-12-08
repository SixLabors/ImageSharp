// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics.CodeAnalysis;

namespace XUnit;

internal static class StaticReflectionConstants
{
    // ConditionalTestDiscoverer looks at all fields/methods/properties recursively.
    public const DynamicallyAccessedMemberTypes ConditionalMemberKinds =
        DynamicallyAccessedMemberTypes.PublicConstructors |
        DynamicallyAccessedMemberTypes.PublicMethods |
        DynamicallyAccessedMemberTypes.PublicProperties;
}
