// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.DotNet.XUnitExtensions;
using XUnit;

namespace Xunit;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class ConditionalFactAttribute : FactAttribute
{
    [DynamicallyAccessedMembers(StaticReflectionConstants.ConditionalMemberKinds)]
    public Type CalleeType { get; private set; }

    public string[] ConditionMemberNames { get; private set; }

    public ConditionalFactAttribute(
        [DynamicallyAccessedMembers(StaticReflectionConstants.ConditionalMemberKinds)]
        Type calleeType,
        params string[] conditionMemberNames)
    {
        this.CalleeType = calleeType;
        this.ConditionMemberNames = conditionMemberNames;
        string skipReason = ConditionalTestDiscoverer.EvaluateSkipConditions(calleeType, conditionMemberNames);
        if (skipReason != null)
        {
            this.Skip = skipReason;
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConditionalFactAttribute"/> class without conditions.
    /// This constructor receives the source information that xUnit passes to fact attributes.
    /// </summary>
    /// <param name="sourceFilePath">The source file that contains the test.</param>
    /// <param name="sourceLineNumber">The line number of the test in the source file.</param>
    public ConditionalFactAttribute([CallerFilePath] string sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        this.CalleeType = typeof(object);
        this.ConditionMemberNames = [];
    }

    [Obsolete(
        "Use the overload that takes a Type parameter: ConditionalFact(typeof(MyClass), nameof(MyCondition)).")]
    public ConditionalFactAttribute(params string[] conditionMemberNames) => this.ConditionMemberNames = conditionMemberNames;
}
