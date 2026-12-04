// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// A modular tree before tokenization: each split names both of its children, in any node order.
/// </summary>
/// <remarks>
/// Tree learning, the predefined trees and the tree merge append nodes in their own order. Tokenization then writes the nodes
/// breadth-first, which gives the decoded form with adjacent children.
/// </remarks>
internal sealed class JxlModularEncoderTree : IDisposable
{
    /// <summary>
    /// The node capacity of a new tree.
    /// </summary>
    private const int InitialCapacity = 64;

    /// <summary>
    /// The allocator of the node storage.
    /// </summary>
    private readonly MemoryAllocator allocator;

    /// <summary>
    /// The node storage. Its length is the capacity.
    /// </summary>
    private IMemoryOwner<Node> owner;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlModularEncoderTree"/> class with no nodes.
    /// </summary>
    /// <param name="allocator">The allocator of the node storage.</param>
    public JxlModularEncoderTree(MemoryAllocator allocator)
    {
        this.allocator = allocator;
        this.owner = allocator.Allocate<Node>(InitialCapacity);
    }

    /// <summary>
    /// Gets the number of nodes.
    /// </summary>
    public int Count { get; private set; }

    /// <summary>
    /// Gets the nodes.
    /// </summary>
    public Span<Node> Nodes => this.owner.Memory.Span[..this.Count];

    /// <summary>
    /// Gets the number of tree tokens: two for each split and five for each leaf.
    /// </summary>
    public int TokenCount
    {
        get
        {
            int leafCount = 0;
            foreach (ref readonly Node node in this.Nodes)
            {
                leafCount += node.Property < 0 ? 1 : 0;
            }

            return (2 * this.Count) + (3 * leafCount);
        }
    }

    /// <summary>
    /// Gets a reference to one node.
    /// </summary>
    /// <param name="index">The node index, less than <see cref="Count"/>.</param>
    /// <returns>The node.</returns>
    public ref Node this[int index] => ref this.owner.Memory.Span[index];

    /// <summary>
    /// Appends one node.
    /// </summary>
    /// <param name="node">The node.</param>
    public void Add(in Node node) => this.Append(1)[0] = node;

    /// <summary>
    /// Appends nodes that the caller writes.
    /// </summary>
    /// <param name="count">The number of nodes to append.</param>
    /// <returns>
    /// The appended nodes, in order. Their values are undefined until the caller writes them. The span is valid until the next append.
    /// </returns>
    /// <remarks>
    /// A caller that knows its node count appends all nodes at once, so the storage grows at most once and the nodes are written
    /// through one span instead of one storage lookup for each node.
    /// </remarks>
    public Span<Node> Append(int count)
    {
        Span<Node> nodes = this.owner.Memory.Span;
        int required = this.Count + count;
        if (required > nodes.Length)
        {
            // At least double the storage. The old nodes move to the new storage before the old storage returns to the pool.
            IMemoryOwner<Node> replacement = this.allocator.Allocate<Node>(Math.Max(required, nodes.Length * 2));
            Span<Node> replacementNodes = replacement.Memory.Span;
            nodes[..this.Count].CopyTo(replacementNodes);
            this.owner.Dispose();
            this.owner = replacement;
            nodes = replacementNodes;
        }

        Span<Node> appended = nodes.Slice(this.Count, count);
        this.Count = required;
        return appended;
    }

    /// <summary>
    /// Removes all nodes. The storage stays.
    /// </summary>
    public void Clear() => this.Count = 0;

    /// <inheritdoc/>
    public void Dispose() => this.owner.Dispose();

    /// <summary>
    /// One tree node: a split with two children, or a leaf with its predictor.
    /// </summary>
    public struct Node
    {
        /// <summary>
        /// The split property, or -1 for a leaf.
        /// </summary>
        public int Property;

        /// <summary>
        /// The split value. A sample whose property is greater than this value goes to <see cref="LeftChild"/>.
        /// </summary>
        public int SplitValue;

        /// <summary>
        /// The child for the samples whose property is greater than the split value.
        /// </summary>
        public int LeftChild;

        /// <summary>
        /// The child for the other samples.
        /// </summary>
        public int RightChild;

        /// <summary>
        /// The leaf predictor.
        /// </summary>
        public JxlModularTreePredictor Predictor;

        /// <summary>
        /// The leaf predictor offset, which the decoder adds to the prediction.
        /// </summary>
        public long PredictorOffset;

        /// <summary>
        /// The positive leaf residual multiplier.
        /// </summary>
        public uint Multiplier;

        /// <summary>
        /// Gets a leaf with no offset and multiplier 1.
        /// </summary>
        /// <param name="predictor">The leaf predictor.</param>
        /// <returns>The leaf.</returns>
        public static Node Leaf(JxlModularTreePredictor predictor) => new() { Property = -1, Predictor = predictor, Multiplier = 1 };

        /// <summary>
        /// Gets a split.
        /// </summary>
        /// <param name="property">The split property.</param>
        /// <param name="splitValue">The split value.</param>
        /// <param name="leftChild">The child for the samples whose property is greater than the split value.</param>
        /// <param name="rightChild">The child for the other samples.</param>
        /// <returns>The split.</returns>
        public static Node Split(int property, int splitValue, int leftChild, int rightChild)
            => new() { Property = property, SplitValue = splitValue, LeftChild = leftChild, RightChild = rightChild, Multiplier = 1 };
    }
}
