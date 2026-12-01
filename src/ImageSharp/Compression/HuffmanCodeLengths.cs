// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// Builds length-limited Huffman code lengths from symbol counts. The WebP lossless and the JPEG XL encoders share it.
/// </summary>
internal static class HuffmanCodeLengths
{
    /// <summary>
    /// Builds the code lengths of an optimal Huffman code whose lengths do not exceed a limit.
    /// </summary>
    /// <remarks>
    /// The method builds the Huffman tree of the counts. When the tree is deeper than the limit, it raises the small counts to a
    /// minimum count, which doubles for each new try, and builds the tree again. The method writes only the lengths of the used
    /// symbols, so the caller clears <paramref name="bitDepths"/> first.
    /// </remarks>
    /// <param name="tree">The node scratch, with room for 3 nodes for each used symbol.</param>
    /// <param name="histogram">The count of each symbol.</param>
    /// <param name="histogramSize">The number of symbols.</param>
    /// <param name="treeDepthLimit">The largest code length.</param>
    /// <param name="bitDepths">Receives the code length of each used symbol.</param>
    public static void GenerateOptimalTree(Span<HuffmanTree> tree, ReadOnlySpan<uint> histogram, int histogramSize, int treeDepthLimit, Span<byte> bitDepths)
    {
        uint countMin;
        int treeSizeOrig = 0;

        for (int i = 0; i < histogramSize; i++)
        {
            if (histogram[i] != 0)
            {
                ++treeSizeOrig;
            }
        }

        if (treeSizeOrig == 0)
        {
            return;
        }

        Span<HuffmanTree> treePool = tree[treeSizeOrig..];

        // For block sizes with less than 64k symbols we never need to do a
        // second iteration of this loop.
        for (countMin = 1; ; countMin *= 2)
        {
            int treeSize = treeSizeOrig;

            // We need to pack the Huffman tree in treeDepthLimit bits.
            // So, we try by faking histogram entries to be at least 'countMin'.
            int idx = 0;
            for (int j = 0; j < histogramSize; j++)
            {
                if (histogram[j] != 0)
                {
                    uint count = histogram[j] < countMin ? countMin : histogram[j];
                    tree[idx].TotalCount = (int)count;
                    tree[idx].Value = j;
                    tree[idx].PoolIndexLeft = -1;
                    tree[idx].PoolIndexRight = -1;
                    idx++;
                }
            }

            // Build the Huffman tree.
            Span<HuffmanTree> treeSlice = tree[..treeSize];
            treeSlice.Sort(HuffmanTree.Compare);

            if (treeSize > 1)
            {
                // Normal case.
                int treePoolSize = 0;
                while (treeSize > 1)
                {
                    // Finish when we have only one root.
                    treePool[treePoolSize++] = tree[treeSize - 1];
                    treePool[treePoolSize++] = tree[treeSize - 2];
                    int count = treePool[treePoolSize - 1].TotalCount + treePool[treePoolSize - 2].TotalCount;
                    treeSize -= 2;

                    // Search for the insertion point.
                    int k;
                    for (k = 0; k < treeSize; k++)
                    {
                        if (tree[k].TotalCount <= count)
                        {
                            break;
                        }
                    }

                    int endIdx = k + 1;
                    int num = treeSize - k;
                    int startIdx = endIdx + num - 1;
                    for (int i = startIdx; i >= endIdx; i--)
                    {
                        tree[i] = tree[i - 1];
                    }

                    tree[k].TotalCount = count;
                    tree[k].Value = -1;
                    tree[k].PoolIndexLeft = treePoolSize - 1;
                    tree[k].PoolIndexRight = treePoolSize - 2;
                    treeSize++;
                }

                SetBitDepths(tree, treePool, bitDepths, 0);
            }
            else if (treeSize == 1)
            {
                // Trivial case: only one element.
                bitDepths[tree[0].Value] = 1;
            }

            // Test if this Huffman tree satisfies our 'treeDepthLimit' criteria.
            int maxDepth = bitDepths[0];
            for (int j = 1; j < histogramSize; j++)
            {
                if (maxDepth < bitDepths[j])
                {
                    maxDepth = bitDepths[j];
                }
            }

            if (maxDepth <= treeDepthLimit)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Walks a Huffman tree and sets the code length of each leaf symbol to its depth.
    /// </summary>
    /// <param name="tree">The tree. The first node is the root of the walk.</param>
    /// <param name="pool">The pool that holds the child nodes.</param>
    /// <param name="bitDepths">Receives the code length of each symbol.</param>
    /// <param name="level">The depth of the root node.</param>
    private static void SetBitDepths(ReadOnlySpan<HuffmanTree> tree, Span<HuffmanTree> pool, Span<byte> bitDepths, int level)
    {
        if (tree[0].PoolIndexLeft >= 0)
        {
            SetBitDepths(pool[tree[0].PoolIndexLeft..], pool, bitDepths, level + 1);
            SetBitDepths(pool[tree[0].PoolIndexRight..], pool, bitDepths, level + 1);
        }
        else
        {
            bitDepths[tree[0].Value] = (byte)level;
        }
    }
}
