// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Collections;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp;

/// <summary>
/// Encapsulates a pixel-specific collection of <see cref="ImageFrame{T}"/> instances
/// that make up an <see cref="Image{T}"/>.
/// </summary>
/// <typeparam name="TPixel">The type of the pixel.</typeparam>
public sealed class ImageFrameCollection<TPixel> : ImageFrameCollection, IEnumerable<ImageFrame<TPixel>>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly IList<ImageFrame<TPixel>> frames = [];
    private readonly Image<TPixel> parent;

    /// <summary>
    /// Initializes a new instance of the <see cref="ImageFrameCollection{TPixel}"/> class with a solid background.
    /// </summary>
    /// <param name="parent">The image that owns the collection.</param>
    /// <param name="width">The number of pixels in each row.</param>
    /// <param name="height">The number of rows.</param>
    /// <param name="backgroundColor">The initial color of every pixel in the root frame.</param>
    internal ImageFrameCollection(Image<TPixel> parent, int width, int height, TPixel backgroundColor)
    {
        this.parent = parent ?? throw new ArgumentNullException(nameof(parent));

        this.frames.Add(new ImageFrame<TPixel>(parent.Configuration, width, height, backgroundColor));
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ImageFrameCollection{TPixel}"/> class with tightly packed rows.
    /// </summary>
    /// <param name="parent">The image that owns the collection.</param>
    /// <param name="width">The number of pixels in each row.</param>
    /// <param name="height">The number of rows.</param>
    /// <param name="memorySource">The pixel memory for the root frame.</param>
    internal ImageFrameCollection(Image<TPixel> parent, int width, int height, MemoryGroup<TPixel> memorySource)
        : this(parent, width, height, width, memorySource)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ImageFrameCollection{TPixel}"/> class with a specified row stride.
    /// </summary>
    /// <param name="parent">The image that owns the collection.</param>
    /// <param name="width">The number of pixels in each row.</param>
    /// <param name="height">The number of rows.</param>
    /// <param name="rowStride">The distance in pixels between the starts of consecutive rows.</param>
    /// <param name="memorySource">The pixel memory for the root frame.</param>
    internal ImageFrameCollection(Image<TPixel> parent, int width, int height, int rowStride, MemoryGroup<TPixel> memorySource)
    {
        this.parent = parent ?? throw new ArgumentNullException(nameof(parent));

        this.frames.Add(new ImageFrame<TPixel>(parent.Configuration, width, height, rowStride, memorySource));
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ImageFrameCollection{TPixel}"/> class with the supplied frames.
    /// </summary>
    /// <param name="parent">The image that owns the collection.</param>
    /// <param name="frames">The frames to add. The collection takes ownership of each frame.</param>
    internal ImageFrameCollection(Image<TPixel> parent, IEnumerable<ImageFrame<TPixel>> frames)
    {
        Guard.NotNull(parent, nameof(parent));
        Guard.NotNull(frames, nameof(frames));

        this.parent = parent;

        // The first frame sets the dimensions. Each subsequent frame must match it.
        foreach (ImageFrame<TPixel> f in frames)
        {
            this.ValidateFrame(f);
            this.frames.Add(f);
        }

        // Every image needs a root frame, even if it has no animation.
        if (this.frames.Count == 0)
        {
            throw new ArgumentException("Must not be empty.", nameof(frames));
        }
    }

    /// <summary>
    /// Gets the number of frames.
    /// </summary>
    public override int Count => this.frames.Count;

    /// <summary>
    /// Gets the root frame.
    /// </summary>
    public new ImageFrame<TPixel> RootFrame
    {
        get
        {
            this.EnsureNotDisposed();

            // frame collection would always contain at least 1 frame
            // the only exception is when collection is disposed what is checked via EnsureNotDisposed() call
            return this.frames[0];
        }
    }

    /// <summary>
    /// Gets root frame accessor in unsafe manner without any checks.
    /// </summary>
    /// <remarks>
    /// This property is most likely to be called from <see cref="Image{TPixel}"/> for indexing pixels.
    /// <see cref="Image{TPixel}"/> already checks if it was disposed before querying for root frame.
    /// </remarks>
    internal ImageFrame<TPixel> RootFrameUnsafe => this.frames[0];

    /// <inheritdoc />
    protected override ImageFrame NonGenericRootFrame => this.RootFrame;

    /// <summary>
    /// Gets the <see cref="ImageFrame{TPixel}"/> at the specified index.
    /// </summary>
    /// <value>
    /// The <see cref="ImageFrame{TPixel}"/>.
    /// </value>
    /// <param name="index">The index.</param>
    /// <returns>The <see cref="ImageFrame{TPixel}"/> at the specified index.</returns>
    public new ImageFrame<TPixel> this[int index]
    {
        get
        {
            this.EnsureNotDisposed();

            return this.frames[index];
        }
    }

    /// <inheritdoc />
    public override int IndexOf(ImageFrame frame)
    {
        this.EnsureNotDisposed();

        return frame is ImageFrame<TPixel> specific ? this.frames.IndexOf(specific) : -1;
    }

    /// <summary>
    /// Determines the index of a specific <paramref name="frame"/> in the <seealso cref="ImageFrameCollection{TPixel}"/>.
    /// </summary>
    /// <param name="frame">The <seealso cref="ImageFrame{TPixel}"/> to locate in the <seealso cref="ImageFrameCollection{TPixel}"/>.</param>
    /// <returns>The index of item if found in the list; otherwise, -1.</returns>
    public int IndexOf(ImageFrame<TPixel> frame)
    {
        this.EnsureNotDisposed();

        return this.frames.IndexOf(frame);
    }

    /// <summary>
    /// Clones and inserts the <paramref name="source"/> into the <seealso cref="ImageFrameCollection{TPixel}"/> at the specified <paramref name="index"/>.
    /// </summary>
    /// <param name="index">The zero-based index to insert the frame at.</param>
    /// <param name="source">The <seealso cref="ImageFrame{TPixel}"/> to clone and insert into the <seealso cref="ImageFrameCollection{TPixel}"/>.</param>
    /// <exception cref="ArgumentException">Frame must have the same dimensions as the image.</exception>
    /// <returns>The cloned <see cref="ImageFrame{TPixel}"/>.</returns>
    public ImageFrame<TPixel> InsertFrame(int index, ImageFrame<TPixel> source)
    {
        this.EnsureNotDisposed();

        this.ValidateFrame(source);
        ImageFrame<TPixel> clonedFrame = source.Clone(this.parent.Configuration);
        this.frames.Insert(index, clonedFrame);
        return clonedFrame;
    }

    /// <summary>
    /// Clones the <paramref name="source"/> frame and appends the clone to the end of the collection.
    /// </summary>
    /// <param name="source">The raw pixel data to generate the <seealso cref="ImageFrame{TPixel}"/> from.</param>
    /// <returns>The cloned <see cref="ImageFrame{TPixel}"/>.</returns>
    public ImageFrame<TPixel> AddFrame(ImageFrame<TPixel> source)
    {
        this.EnsureNotDisposed();

        this.ValidateFrame(source);
        ImageFrame<TPixel> clonedFrame = source.Clone(this.parent.Configuration);
        this.frames.Add(clonedFrame);
        return clonedFrame;
    }

    /// <summary>
    /// Creates a new frame from the pixel data with the same dimensions as the other frames and inserts the
    /// new frame at the end of the collection.
    /// </summary>
    /// <param name="source">The raw pixel data to generate the <seealso cref="ImageFrame{TPixel}"/> from.</param>
    /// <returns>The new <see cref="ImageFrame{TPixel}"/>.</returns>
    public ImageFrame<TPixel> AddFrame(ReadOnlySpan<TPixel> source)
    {
        this.EnsureNotDisposed();

        ImageFrame<TPixel> frame = ImageFrame.LoadPixelData(
            this.parent.Configuration,
            source,
            this.RootFrame.Width,
            this.RootFrame.Height);
        this.frames.Add(frame);
        return frame;
    }

    /// <summary>
    /// Creates a new frame from the pixel data with the same dimensions as the other frames and inserts the
    /// new frame at the end of the collection.
    /// </summary>
    /// <param name="source">The raw pixel data to generate the <seealso cref="ImageFrame{TPixel}"/> from.</param>
    /// <returns>The new <see cref="ImageFrame{TPixel}"/>.</returns>
    public ImageFrame<TPixel> AddFrame(TPixel[] source)
    {
        Guard.NotNull(source, nameof(source));

        return this.AddFrame(source.AsSpan());
    }

    /// <summary>
    /// Removes the frame at the specified index and frees all freeable resources associated with it.
    /// </summary>
    /// <param name="index">The zero-based index of the frame to remove.</param>
    /// <exception cref="InvalidOperationException">Cannot remove last frame.</exception>
    public override void RemoveFrame(int index)
    {
        this.EnsureNotDisposed();

        if (index == 0 && this.Count == 1)
        {
            throw new InvalidOperationException("Cannot remove last frame.");
        }

        ImageFrame<TPixel> frame = this.frames[index];
        this.frames.RemoveAt(index);
        frame.Dispose();
    }

    /// <inheritdoc />
    public override bool Contains(ImageFrame frame)
    {
        this.EnsureNotDisposed();

        return frame is ImageFrame<TPixel> specific && this.frames.Contains(specific);
    }

    /// <summary>
    /// Determines whether the <seealso cref="ImageFrameCollection{TPixel}"/> contains the <paramref name="frame"/>.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <returns>
    ///   <c>true</c> if the <seealso cref="ImageFrameCollection{TPixel}"/> contains the specified frame; otherwise, <c>false</c>.
    /// </returns>
    public bool Contains(ImageFrame<TPixel> frame)
    {
        this.EnsureNotDisposed();

        return this.frames.Contains(frame);
    }

    /// <summary>
    /// Moves an <seealso cref="ImageFrame{TPixel}"/> from <paramref name="sourceIndex"/> to <paramref name="destinationIndex"/>.
    /// </summary>
    /// <param name="sourceIndex">The zero-based index of the frame to move.</param>
    /// <param name="destinationIndex">The index to move the frame to.</param>
    public override void MoveFrame(int sourceIndex, int destinationIndex)
    {
        this.EnsureNotDisposed();

        if (sourceIndex == destinationIndex)
        {
            return;
        }

        ImageFrame<TPixel> frameAtIndex = this.frames[sourceIndex];
        this.frames.RemoveAt(sourceIndex);
        this.frames.Insert(destinationIndex, frameAtIndex);
    }

    /// <summary>
    /// Removes the frame at the specified index and creates a new image with only the removed frame
    /// with the same metadata as the original image.
    /// </summary>
    /// <param name="index">The zero-based index of the frame to export.</param>
    /// <exception cref="InvalidOperationException">Cannot remove last frame.</exception>
    /// <returns>The new <see cref="Image{TPixel}"/> with the specified frame.</returns>
    public new Image<TPixel> ExportFrame(int index)
    {
        this.EnsureNotDisposed();

        ImageFrame<TPixel> frame = this[index];

        if (this.Count == 1 && this.frames.Contains(frame))
        {
            throw new InvalidOperationException("Cannot remove last frame.");
        }

        this.frames.Remove(frame);

        return new Image<TPixel>(this.parent.Configuration, this.parent.Metadata.DeepClone(), new[] { frame });
    }

    /// <summary>
    /// Creates an <see cref="Image{T}"/> with only the frame at the specified index
    /// with the same metadata as the original image.
    /// </summary>
    /// <param name="index">The zero-based index of the frame to clone.</param>
    /// <returns>The new <see cref="Image{TPixel}"/> with the specified frame.</returns>
    public new Image<TPixel> CloneFrame(int index)
    {
        this.EnsureNotDisposed();

        ImageFrame<TPixel> frame = this[index];
        ImageFrame<TPixel> clonedFrame = frame.Clone();
        return new Image<TPixel>(this.parent.Configuration, this.parent.Metadata.DeepClone(), new[] { clonedFrame });
    }

    /// <summary>
    /// Creates a new <seealso cref="ImageFrame{TPixel}" /> and appends it to the end of the collection.
    /// </summary>
    /// <returns>
    /// The new <see cref="ImageFrame{TPixel}" />.
    /// </returns>
    public new ImageFrame<TPixel> CreateFrame()
    {
        this.EnsureNotDisposed();

        ImageFrame<TPixel> frame = new(
            this.parent.Configuration,
            this.RootFrame.Width,
            this.RootFrame.Height);
        this.frames.Add(frame);
        return frame;
    }

    /// <inheritdoc />
    protected override IEnumerator<ImageFrame> NonGenericGetEnumerator() => this.frames.GetEnumerator();

    /// <inheritdoc />
    protected override ImageFrame NonGenericGetFrame(int index) => this[index];

    /// <inheritdoc />
    protected override ImageFrame NonGenericInsertFrame(int index, ImageFrame source)
    {
        Guard.NotNull(source, nameof(source));

        if (source is ImageFrame<TPixel> compatibleSource)
        {
            return this.InsertFrame(index, compatibleSource);
        }

        ImageFrame<TPixel> result = this.CopyNonCompatibleFrame(source);
        this.frames.Insert(index, result);
        return result;
    }

    /// <inheritdoc />
    protected override ImageFrame NonGenericAddFrame(ImageFrame source)
    {
        Guard.NotNull(source, nameof(source));

        if (source is ImageFrame<TPixel> compatibleSource)
        {
            return this.AddFrame(compatibleSource);
        }

        ImageFrame<TPixel> result = this.CopyNonCompatibleFrame(source);
        this.frames.Add(result);
        return result;
    }

    /// <inheritdoc />
    protected override Image NonGenericExportFrame(int index) => this.ExportFrame(index);

    /// <inheritdoc />
    protected override Image NonGenericCloneFrame(int index) => this.CloneFrame(index);

    /// <inheritdoc />
    protected override ImageFrame NonGenericCreateFrame(Color backgroundColor) =>
        this.CreateFrame(backgroundColor.ToPixel<TPixel>(this.parent.Configuration));

    /// <inheritdoc />
    protected override ImageFrame NonGenericCreateFrame() => this.CreateFrame();

    /// <summary>
    /// Creates a new <seealso cref="ImageFrame{TPixel}" /> and appends it to the end of the collection.
    /// </summary>
    /// <param name="backgroundColor">The background color to initialize the pixels with.</param>
    /// <returns>
    /// The new <see cref="ImageFrame{TPixel}" />.
    /// </returns>
    public ImageFrame<TPixel> CreateFrame(TPixel backgroundColor)
    {
        ImageFrame<TPixel> frame = new(
            this.parent.Configuration,
            this.RootFrame.Width,
            this.RootFrame.Height,
            backgroundColor);
        this.frames.Add(frame);
        return frame;
    }

    /// <inheritdoc/>
    public IEnumerator<ImageFrame<TPixel>> GetEnumerator()
    {
        this.EnsureNotDisposed();

        return this.frames.GetEnumerator();
    }

    /// <inheritdoc/>
    IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();

    /// <summary>
    /// Checks that the frame exists and matches the dimensions of the root frame, if present.
    /// </summary>
    /// <param name="frame">The frame to add.</param>
    private void ValidateFrame(ImageFrame<TPixel> frame)
    {
        Guard.NotNull(frame, nameof(frame));

        if (this.Count != 0)
        {
            if (this.RootFrame.Width != frame.Width || this.RootFrame.Height != frame.Height)
            {
                throw new ArgumentException("Frame must have the same dimensions as the image.", nameof(frame));
            }
        }
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (ImageFrame<TPixel> f in this.frames)
            {
                f.Dispose();
            }

            this.frames.Clear();
        }
    }

    /// <summary>
    /// Copies the frame and converts its pixels to the format of the parent image.
    /// </summary>
    /// <param name="source">The frame to copy.</param>
    /// <returns>A frame with its own pixel buffer and metadata.</returns>
    private ImageFrame<TPixel> CopyNonCompatibleFrame(ImageFrame source)
    {
        ImageFrame<TPixel> result = new(
            this.parent.Configuration,
            source.Size,
            source.Metadata.DeepClone());
        source.CopyPixelsTo(result.PixelBuffer);
        return result;
    }
}
