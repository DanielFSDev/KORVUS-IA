using Korvus.Class;
using Korvus.Other;
using Other;
using SharpGen.Runtime;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using LogLevel = Other.LogManager.LogLevel;

namespace AILogic
{

    internal class CaptureManager
    {
        #region Variables
        private string _currentCaptureMethod = "";
        private bool _directXFailedPermanently = false;

        public Bitmap? screenCaptureBitmap { get; private set; }

        private ID3D11Device? _dxDevice;
        private IDXGIOutputDuplication? _deskDuplication;
        private ID3D11Texture2D? _stagingTex;
        private ID3D11Texture2D? _wideStagingTex;
        private Rectangle _preparedWideBox;
        private bool _hasPreparedDxgiWideFrame;

        private Bitmap? _saveBitmap;
        private Bitmap? _wideCaptureBitmap;

        private static readonly Stopwatch _clock = Stopwatch.StartNew();
        private const double FrameCacheTimeoutMs = 15.0;

        private float[]? _cachedFloatArray;
        private float[]? _screenGrabScratch;
        private Rectangle _cachedFloatBounds;
        private double _lastFloatMs = double.NegativeInfinity;

        private Bitmap? _cachedFrame;
        private Rectangle _cachedFrameBounds;
        private double _lastFrameMs = double.NegativeInfinity;

        private static readonly float[] _byteToFloatLut = CreateByteToFloatLut();

        public readonly object _displayLock = new();
        public bool _displayChangesPending { get; set; } = false;

        private int _consecutiveFailures = 0;
        private const int MAX_CONSECUTIVE_FAILURES = 5;

        private bool _dxEverInitialized = false;
        private int _dxInitFailures = 0;
        private const int MAX_DX_INIT_FAILURES = 3;

        public bool LastCaptureWasTimeout { get; private set; }
        #endregion

        #region Handlers
        public CaptureManager()
        {
            DisplayManager.DisplayChanged += OnDisplayChanged;
        }

        private void OnDisplayChanged(object? sender, DisplayChangedEventArgs e)
        {

            lock (_displayLock)
            {
                _displayChangesPending = true;
                _consecutiveFailures = 0;
                _cachedFloatArray = null;
                _cachedFrameBounds = Rectangle.Empty;
                _lastFloatMs = double.NegativeInfinity;
                _lastFrameMs = double.NegativeInfinity;
            }
            LogManager.Log(LogLevel.Info, $"Display change detected ({e.Bounds.Width}x{e.Bounds.Height}). DirectX resources will be reinitialized.");
        }

        public void HandlePendingDisplayChanges()
        {
            bool shouldReinit;
            lock (_displayLock)
            {
                shouldReinit = _displayChangesPending;
            }

            if (!shouldReinit) return;

            try
            {
                // Refresh display bounds outside _displayLock first so DXGI & overlays match the active mode.
                DisplayManager.ForceRefresh();

                lock (_displayLock)
                {
                    if (!_displayChangesPending) return;
                    InitializeDxgiDuplication();
                    _displayChangesPending = false;
                }
            }
            catch (Exception ex)
            {
                LogManager.Log(LogLevel.Error, $"Failed to handle pending display change: {ex.Message}");
            }
        }
        #endregion

        #region DirectX init
        public void InitializeDxgiDuplication()
        {
            DisposeDxgiResources();
            try
            {
                var currentDisplay = DisplayManager.CurrentDisplay;
                if (currentDisplay == null)
                {
                    LogManager.Log(LogLevel.Error, "No current display available. DisplayManager may not be initialized.");
                    throw new InvalidOperationException("No current display available. DisplayManager may not be initialized.");
                }

                using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
                IDXGIOutput1? targetOutput1 = null;
                IDXGIAdapter1? targetAdapter = null;
                bool foundTarget = false;

                for (uint adapterIndex = 0;
                    factory.EnumAdapters1(adapterIndex, out var adapter).Success;
                    adapterIndex++)
                {
                    LogManager.Log(LogLevel.Info, $"Checking Adapter {adapterIndex}: {adapter.Description.Description.TrimEnd('\0')}");

                    for (uint outputIndex = 0;
                        adapter.EnumOutputs(outputIndex, out var output).Success;
                        outputIndex++)
                    {
                        using (output)
                        {
                            var output1 = output.QueryInterface<IDXGIOutput1>();
                            var outputDesc = output1.Description;
                            var outputBounds = new Vortice.Mathematics.Rect(
                                outputDesc.DesktopCoordinates.Left,
                                outputDesc.DesktopCoordinates.Top,
                                outputDesc.DesktopCoordinates.Right - outputDesc.DesktopCoordinates.Left,
                                outputDesc.DesktopCoordinates.Bottom - outputDesc.DesktopCoordinates.Top);
                            LogManager.Log(LogLevel.Info, $"Found Output {outputIndex}: DeviceName = '{outputDesc.DeviceName.TrimEnd('\0')}', Bounds = {outputBounds}");

                            bool nameMatch = currentDisplay?.DeviceName != null && outputDesc.DeviceName.TrimEnd('\0') == currentDisplay.DeviceName.TrimEnd('\0');
                            bool boundsMatch = currentDisplay?.Bounds != null && outputBounds.Equals(currentDisplay.Bounds);

                            if (nameMatch || boundsMatch)
                            {
                                targetOutput1 = output1;
                                targetAdapter = adapter;
                                foundTarget = true;
                                break;
                            }
                            output1.Dispose();
                        }
                    }

                    if (foundTarget) break;
                    adapter.Dispose();
                }

                if (!foundTarget)
                {
                    int targetIndex = currentDisplay?.Index ?? 0;
                    int currentIndex = 0;

                    for (uint adapterIndex = 0;
                        factory.EnumAdapters1(adapterIndex, out var adapter).Success;
                        adapterIndex++)
                    {
                        for (uint outputIndex = 0;
                            adapter.EnumOutputs(outputIndex, out var output).Success;
                            outputIndex++)
                        {
                            if (currentIndex == targetIndex)
                            {
                                LogManager.Log(LogLevel.Warning, $"Could not match display by name or bounds. Found a fallback index, {targetIndex}.");
                                targetOutput1 = output.QueryInterface<IDXGIOutput1>();
                                targetAdapter = adapter;
                                output.Dispose();
                                foundTarget = true;
                                break;
                            }
                            currentIndex++;
                            output.Dispose();
                        }

                        if (foundTarget) break;
                        adapter.Dispose();
                    }
                }

                if (targetAdapter == null || targetOutput1 == null)
                {
                    LogManager.Log(LogLevel.Error, "No suitable display output found for DirectX capture.", true, 6000);
                    throw new Exception("No suitable display output found");
                }

                FeatureLevel[] featureLevels = {
                    FeatureLevel.Level_12_2,
                    FeatureLevel.Level_12_1,
                    FeatureLevel.Level_12_0,
                    FeatureLevel.Level_11_1,
                    FeatureLevel.Level_11_0,
                    FeatureLevel.Level_10_1,
                    FeatureLevel.Level_10_0,
                    FeatureLevel.Level_9_3,
                    FeatureLevel.Level_9_2,
                    FeatureLevel.Level_9_1
                };

                var result = D3D11.D3D11CreateDevice(
                    targetAdapter,
                    DriverType.Unknown,
                    DeviceCreationFlags.None,
                    featureLevels,
                    out _dxDevice);

                if (result.Failure || _dxDevice == null)
                {
                    result = D3D11.D3D11CreateDevice(
                      targetAdapter,
                      DriverType.Unknown,
                      DeviceCreationFlags.None,
                      null,
                      out _dxDevice);

                    if (result.Failure || _dxDevice == null)
                    {
                        LogManager.Log(LogLevel.Error, $"Failed to create D3D11 device: {result}", true, 6000);
                        throw new Exception($"Failed to create D3D11 device: {result}");
                    }
                }

                _deskDuplication = targetOutput1.DuplicateOutput(_dxDevice);
                _consecutiveFailures = 0;

                targetOutput1.Dispose();
                targetAdapter.Dispose();

                _dxEverInitialized = true;
                _dxInitFailures = 0;

                LogManager.Log(LogLevel.Info, "DirectX Desktop Duplication initialized successfully.");
            }
            catch (SharpGenException ex) when (ex.ResultCode == Vortice.DXGI.ResultCode.Unsupported || ex.HResult == unchecked((int)0x887A0004))
            {
                LogManager.Log(LogLevel.Error, $"DirectX Desktop Duplication not supported on this system: {ex.Message}", true, 6000);
                _directXFailedPermanently = true;
                DisposeDxgiResources();

                AimSettings.ScreenCaptureMethod = "GDI+";
                _currentCaptureMethod = "GDI+";

                LogManager.Log(LogLevel.Error, "DirectX Desktop Duplication not supported on this system. Switched to GDI+ capture.", true, 6000);
            }
            catch (Exception ex)
            {
                DisposeDxgiResources();
                _dxInitFailures++;

                if (!_dxEverInitialized && _dxInitFailures >= MAX_DX_INIT_FAILURES)
                {
                    _directXFailedPermanently = true;
                    AimSettings.ScreenCaptureMethod = "GDI+";
                    _currentCaptureMethod = "GDI+";
                    LogManager.Log(LogLevel.Error,
                        $"DirectX indisponível neste PC ({ex.Message}). Usando captura GDI+.", true, 6000);
                    return;
                }

                LogManager.Log(LogLevel.Error, $"Failed to initialize DirectX Desktop Duplication: {ex.Message}", true, 6000);
                throw;
            }
        }
        #endregion

        #region Capture -> float (single stage)

        public bool CaptureToFloat(Rectangle detectionBox, float[] result, int imageSize, bool allowStaleCache, bool needBitmap, out Bitmap? bitmapForSaving, Rectangle? prepareWideBox = null)
        {
            bitmapForSaving = null;
            _hasPreparedDxgiWideFrame = false;
            LastCaptureWasTimeout = false;
            string selectedMethod = AimSettings.ScreenCaptureMethod;

            if (_directXFailedPermanently && selectedMethod == "DirectX")
            {
                AimSettings.ScreenCaptureMethod = "GDI+";
                selectedMethod = "GDI+";
                _currentCaptureMethod = "GDI+";
            }

            if (selectedMethod != _currentCaptureMethod)
            {
                screenCaptureBitmap?.Dispose();
                screenCaptureBitmap = null;
                _currentCaptureMethod = selectedMethod;

                if (selectedMethod == "GDI+")
                    DisposeDxgiResources();
                else
                    InitializeDxgiDuplication();
            }

            if (selectedMethod == "DirectX" && !_directXFailedPermanently)
                return DirectXToFloat(detectionBox, result, imageSize, allowStaleCache, needBitmap, out bitmapForSaving, prepareWideBox);

            return GdiToFloat(detectionBox, result, imageSize, allowStaleCache, needBitmap, out bitmapForSaving);
        }

        private unsafe bool DirectXToFloat(Rectangle detectionBox, float[] result, int imageSize, bool allowStaleCache, bool needBitmap, out Bitmap? bitmapForSaving, Rectangle? prepareWideBox = null)
        {
            bitmapForSaving = null;
            int w = detectionBox.Width;
            int h = detectionBox.Height;
            bool frameAcquired = false;
            IDXGIResource? desktopResource = null;

            try
            {
                HandlePendingDisplayChanges();

                if (_dxDevice == null || _dxDevice.ImmediateContext == null || _deskDuplication == null)
                {
                    InitializeDxgiDuplication();
                    if (_dxDevice == null || _dxDevice.ImmediateContext == null || _deskDuplication == null)
                    {
                        lock (_displayLock) { _displayChangesPending = true; }
                        return ConvertCachedFrameToFloat(detectionBox, result, allowStaleCache, needBitmap, out bitmapForSaving);
                    }
                }

                if (_stagingTex == null ||
                    _stagingTex.Description.Width != w ||
                    _stagingTex.Description.Height != h)
                {
                    _stagingTex?.Dispose();
                    _stagingTex = _dxDevice.CreateTexture2D(new Texture2DDescription
                    {
                        Width = (uint)w,
                        Height = (uint)h,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new(1, 0),
                        Usage = ResourceUsage.Staging,
                        CPUAccessFlags = CpuAccessFlags.Read,
                        BindFlags = BindFlags.None
                    });
                }

                // Wait up to one 60Hz frame (16ms) when healthy: AcquireNextFrame returns immediately (<0.1ms)
                // as soon as the next game frame presents, avoiding false WaitTimeout storms at 60–100 FPS.
                int timeout = _consecutiveFailures > 0 ? 4 : 16;
                var result3 = _deskDuplication!.AcquireNextFrame((uint)timeout, out var frameInfo, out desktopResource);

                if (result3 == Vortice.DXGI.ResultCode.WaitTimeout)
                {
                    _consecutiveFailures = 0;
                    LastCaptureWasTimeout = true;
                    if (!allowStaleCache)
                        return false;
                    return ConvertCachedFrameToFloat(detectionBox, result, allowStaleCache, needBitmap, out bitmapForSaving);
                }
                else if (result3 == Vortice.DXGI.ResultCode.DeviceRemoved || result3 == Vortice.DXGI.ResultCode.AccessLost)
                {
                    // Resolution/mode switch invalidates DXGI duplication immediately; schedule instant reinit & display refresh.
                    _consecutiveFailures++;
                    lock (_displayLock)
                    {
                        _displayChangesPending = true;
                        _cachedFloatArray = null;
                        _cachedFrameBounds = Rectangle.Empty;
                        _lastFloatMs = double.NegativeInfinity;
                    }
                    return false;
                }
                else if (result3 != Result.Ok)
                {
                    _consecutiveFailures++;
                    return ConvertCachedFrameToFloat(detectionBox, result, allowStaleCache, needBitmap, out bitmapForSaving);
                }

                frameAcquired = true;
                _consecutiveFailures = 0;

                using (var screenTexture = desktopResource.QueryInterface<ID3D11Texture2D>())
                {
                    var texDesc = screenTexture.Description;
                    int texWidth = (int)texDesc.Width;
                    int texHeight = (int)texDesc.Height;

                    if (texWidth > 0 && texHeight > 0 &&
                        (texWidth != DisplayManager.ScreenWidth || texHeight != DisplayManager.ScreenHeight))
                    {
                        LogManager.Log(LogLevel.Info,
                            $"DXGI surface size ({texWidth}x{texHeight}) differs from DisplayManager ({DisplayManager.ScreenWidth}x{DisplayManager.ScreenHeight}); syncing display.");
                        lock (_displayLock)
                        {
                            _displayChangesPending = true;
                            _cachedFloatArray = null;
                            _cachedFrameBounds = Rectangle.Empty;
                            _lastFloatMs = double.NegativeInfinity;
                        }
                        return false;
                    }

                    int relLeft = detectionBox.Left - DisplayManager.ScreenLeft;
                    int relTop = detectionBox.Top - DisplayManager.ScreenTop;
                    int relRight = relLeft + w;
                    int relBottom = relTop + h;

                    int srcLeft = Math.Max(relLeft, 0);
                    int srcTop = Math.Max(relTop, 0);
                    int srcRight = Math.Min(relRight, texWidth);
                    int srcBottom = Math.Min(relBottom, texHeight);

                    if (srcRight <= srcLeft || srcBottom <= srcTop ||
                        srcLeft != relLeft || srcTop != relTop || srcRight != relRight || srcBottom != relBottom)
                    {
                        LogManager.Log(LogLevel.Warning, "Detection box not fully visible; reusing last frame.");
                        return ConvertCachedFrameToFloat(detectionBox, result, allowStaleCache, needBitmap, out bitmapForSaving);
                    }

                    var box = new Box(srcLeft, srcTop, 0, srcRight, srcBottom, 1);
                    _dxDevice.ImmediateContext.CopySubresourceRegion(
                           _stagingTex, 0, 0, 0, 0,
                           screenTexture, 0, box);

                    // Pure GPU-side copy of the wide close-range crop (zero CPU map unless fallback triggers).
                    if (prepareWideBox.HasValue)
                    {
                        Rectangle wb = prepareWideBox.Value;
                        int wLeft = wb.Left - DisplayManager.ScreenLeft;
                        int wTop = wb.Top - DisplayManager.ScreenTop;
                        int wRight = wLeft + wb.Width;
                        int wBottom = wTop + wb.Height;

                        if (wb.Width > 0 && wb.Height > 0 &&
                            wLeft >= 0 && wTop >= 0 &&
                            wRight <= texWidth && wBottom <= texHeight)
                        {
                            if (_wideStagingTex == null ||
                                _wideStagingTex.Description.Width != wb.Width ||
                                _wideStagingTex.Description.Height != wb.Height)
                            {
                                _wideStagingTex?.Dispose();
                                _wideStagingTex = _dxDevice.CreateTexture2D(new Texture2DDescription
                                {
                                    Width = (uint)wb.Width,
                                    Height = (uint)wb.Height,
                                    MipLevels = 1,
                                    ArraySize = 1,
                                    Format = Format.B8G8R8A8_UNorm,
                                    SampleDescription = new(1, 0),
                                    Usage = ResourceUsage.Staging,
                                    CPUAccessFlags = CpuAccessFlags.Read,
                                    BindFlags = BindFlags.None
                                });
                            }

                            var wideGpuBox = new Box(wLeft, wTop, 0, wRight, wBottom, 1);
                            _dxDevice.ImmediateContext.CopySubresourceRegion(
                                _wideStagingTex, 0, 0, 0, 0,
                                screenTexture, 0, wideGpuBox);
                            _preparedWideBox = wb;
                            _hasPreparedDxgiWideFrame = true;
                        }
                    }

                    var map = _dxDevice.ImmediateContext.Map(_stagingTex, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    try
                    {
                        byte* dataPointer = (byte*)map.DataPointer;
                        int rowPitch = (int)map.RowPitch;

                        ConvertBgraToFloatArrayInPlace(dataPointer, rowPitch, result, w, h, imageSize);

                        if (needBitmap)
                        {
                            var bmp = GetOrCreateSaveBitmap(w, h);
                            var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, bmp.PixelFormat);
                            try
                            {
                                byte* dst = (byte*)bd.Scan0;
                                int dstStride = bd.Stride;
                                int copyBytes = Math.Min(rowPitch, dstStride);
                                for (int y = 0; y < h; y++)
                                    Buffer.MemoryCopy(dataPointer + (long)y * rowPitch, dst + (long)y * dstStride, dstStride, copyBytes);
                            }
                            finally
                            {
                                bmp.UnlockBits(bd);
                            }
                            bitmapForSaving = (Bitmap)bmp.Clone();
                            UpdateCacheBitmap(bmp, detectionBox);
                        }
                    }
                    finally
                    {
                        _dxDevice.ImmediateContext.Unmap(_stagingTex, 0);
                    }
                }

                // Only copy 1.23MB float cache when stale cache is actually enabled (benchmark/diagnostics),
                // avoiding redundant per-frame RAM copies on every live gameplay frame.
                if (allowStaleCache)
                {
                    StoreFloatCache(result, detectionBox);
                }
                return true;
            }
            catch (Exception e)
            {
                LogManager.Log(LogLevel.Error, $"DirectX capture error: {e.Message}");
                if (++_consecutiveFailures >= MAX_CONSECUTIVE_FAILURES)
                    lock (_displayLock) { _displayChangesPending = true; }
                return ConvertCachedFrameToFloat(detectionBox, result, allowStaleCache, needBitmap, out bitmapForSaving);
            }
            finally
            {
                desktopResource?.Dispose();
                try
                {
                    if (frameAcquired && _deskDuplication != null)
                        _deskDuplication.ReleaseFrame();
                }
                catch { }
            }
        }

        private unsafe bool GdiToFloat(Rectangle detectionBox, float[] result, int imageSize, bool allowStaleCache, bool needBitmap, out Bitmap? bitmapForSaving)
        {
            bitmapForSaving = null;

            if (_dxDevice != null || _deskDuplication != null)
                DisposeDxgiResources();

            int w = detectionBox.Width;
            int h = detectionBox.Height;

            if (screenCaptureBitmap == null || screenCaptureBitmap.Width != w || screenCaptureBitmap.Height != h)
            {
                screenCaptureBitmap?.Dispose();
                screenCaptureBitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            }

            try
            {
                using (var g = Graphics.FromImage(screenCaptureBitmap))
                {
                    g.CopyFromScreen(detectionBox.Left, detectionBox.Top, 0, 0, detectionBox.Size, CopyPixelOperation.SourceCopy);
                }

                var bd = screenCaptureBitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, screenCaptureBitmap.PixelFormat);
                try
                {
                    byte* scan = (byte*)bd.Scan0;
                    int stride = bd.Stride;
                    ConvertBgraToFloatArrayInPlace(scan, stride, result, w, h, imageSize);
                }
                finally
                {
                    screenCaptureBitmap.UnlockBits(bd);
                }

                if (needBitmap)
                {
                    bitmapForSaving = (Bitmap)screenCaptureBitmap.Clone();
                    UpdateCacheBitmap(screenCaptureBitmap, detectionBox);
                }

                // Only copy 1.23MB float cache when stale cache is actually enabled (benchmark/diagnostics),
                // avoiding redundant per-frame RAM copies on every live gameplay frame.
                if (allowStaleCache)
                {
                    StoreFloatCache(result, detectionBox);
                }
                return true;
            }
            catch (Exception ex)
            {
                LogManager.Log(LogLevel.Error, $"GDI+ screen capture failed: {ex.Message}");
                return false;
            }
        }

        public Bitmap? ScreenGrab(Rectangle detectionBox, bool allowStaleCache = false)
        {
            int w = detectionBox.Width;
            int h = detectionBox.Height;
            int needed = 3 * w * h;
            if (_screenGrabScratch == null || _screenGrabScratch.Length != needed)
                _screenGrabScratch = new float[needed];
            if (CaptureToFloat(detectionBox, _screenGrabScratch, w, allowStaleCache, needBitmap: true, out Bitmap? bmp))
                return bmp;
            return null;
        }

        /// <summary>
        /// Reads the wider close-range region (e.g. 480x480) and bilinear-downsamples it directly
        /// into the model's CHW float tensor (e.g. 320x320). Uses the same-frame DXGI staging texture
        /// when prepared (zero GDI overhead), falling back to GDI+ only when DXGI is unavailable.
        /// </summary>
        public unsafe bool CaptureScaledRegionToFloat(Rectangle wideBox, float[] result, int targetImageSize)
        {
            if (targetImageSize <= 0 || wideBox.Width <= 0 || wideBox.Height <= 0 ||
                result.Length < 3 * targetImageSize * targetImageSize)
            {
                return false;
            }

            if (_hasPreparedDxgiWideFrame &&
                _wideStagingTex != null &&
                _dxDevice?.ImmediateContext != null &&
                _preparedWideBox.Equals(wideBox))
            {
                try
                {
                    var map = _dxDevice.ImmediateContext.Map(_wideStagingTex, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    try
                    {
                        DownsampleBgraToFloatInPlace(
                            (byte*)map.DataPointer,
                            (int)map.RowPitch,
                            wideBox.Width,
                            wideBox.Height,
                            result,
                            targetImageSize);
                    }
                    finally
                    {
                        _dxDevice.ImmediateContext.Unmap(_wideStagingTex, 0);
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    LogManager.Log(LogLevel.Warning, $"DXGI wide-crop read failed, falling back to GDI: {ex.Message}");
                }
            }

            int srcW = wideBox.Width;
            int srcH = wideBox.Height;

            if (_wideCaptureBitmap == null || _wideCaptureBitmap.Width != srcW || _wideCaptureBitmap.Height != srcH)
            {
                _wideCaptureBitmap?.Dispose();
                _wideCaptureBitmap = new Bitmap(srcW, srcH, PixelFormat.Format32bppArgb);
            }

            try
            {
                using (var g = Graphics.FromImage(_wideCaptureBitmap))
                {
                    g.CopyFromScreen(wideBox.Left, wideBox.Top, 0, 0, wideBox.Size, CopyPixelOperation.SourceCopy);
                }

                var bd = _wideCaptureBitmap.LockBits(
                    new Rectangle(0, 0, srcW, srcH),
                    ImageLockMode.ReadOnly,
                    _wideCaptureBitmap.PixelFormat);
                try
                {
                    DownsampleBgraToFloatInPlace((byte*)bd.Scan0, bd.Stride, srcW, srcH, result, targetImageSize);
                }
                finally
                {
                    _wideCaptureBitmap.UnlockBits(bd);
                }

                return true;
            }
            catch (Exception ex)
            {
                LogManager.Log(LogLevel.Warning, $"Wide-crop capture failed: {ex.Message}");
                return false;
            }
        }
        #endregion

        #region Conversion + caching
        private static unsafe void DownsampleBgraToFloatInPlace(
            byte* src,
            int srcStride,
            int srcW,
            int srcH,
            float[] result,
            int dstSize)
        {
            int plane = dstSize * dstSize;
            float scaleX = (float)srcW / dstSize;
            float scaleY = (float)srcH / dstSize;
            int maxX = srcW - 1;
            int maxY = srcH - 1;

            Span<int> x0s = dstSize <= 640 ? stackalloc int[dstSize] : new int[dstSize];
            Span<int> x1s = dstSize <= 640 ? stackalloc int[dstSize] : new int[dstSize];
            Span<float> wxs = dstSize <= 640 ? stackalloc float[dstSize] : new float[dstSize];

            for (int x = 0; x < dstSize; x++)
            {
                float fx = Math.Clamp(((x + 0.5f) * scaleX) - 0.5f, 0f, maxX);
                int x0 = (int)fx;
                x0s[x] = x0 * 4;
                x1s[x] = Math.Min(x0 + 1, maxX) * 4;
                wxs[x] = fx - x0;
            }

            fixed (float* dest = result)
            fixed (float* lut = _byteToFloatLut)
            {
                float* rPtr = dest;
                float* gPtr = dest + plane;
                float* bPtr = dest + plane * 2;

                for (int y = 0; y < dstSize; y++)
                {
                    float fy = Math.Clamp(((y + 0.5f) * scaleY) - 0.5f, 0f, maxY);
                    int y0 = (int)fy;
                    int y1 = Math.Min(y0 + 1, maxY);
                    float wy = fy - y0;
                    float iwy = 1f - wy;

                    byte* row0 = src + (long)y0 * srcStride;
                    byte* row1 = src + (long)y1 * srcStride;
                    int rowStart = y * dstSize;

                    for (int x = 0; x < dstSize; x++)
                    {
                        int ox0 = x0s[x];
                        int ox1 = x1s[x];
                        float wx = wxs[x];
                        float iwx = 1f - wx;

                        float w00 = iwx * iwy;
                        float w10 = wx * iwy;
                        float w01 = iwx * wy;
                        float w11 = wx * wy;

                        byte* p00 = row0 + ox0;
                        byte* p10 = row0 + ox1;
                        byte* p01 = row1 + ox0;
                        byte* p11 = row1 + ox1;

                        int idx = rowStart + x;
                        bPtr[idx] = (lut[p00[0]] * w00) + (lut[p10[0]] * w10) + (lut[p01[0]] * w01) + (lut[p11[0]] * w11);
                        gPtr[idx] = (lut[p00[1]] * w00) + (lut[p10[1]] * w10) + (lut[p01[1]] * w01) + (lut[p11[1]] * w11);
                        rPtr[idx] = (lut[p00[2]] * w00) + (lut[p10[2]] * w10) + (lut[p01[2]] * w01) + (lut[p11[2]] * w11);
                    }
                }
            }
        }
        private static float[] CreateByteToFloatLut()
        {
            var lut = new float[256];
            for (int i = 0; i < 256; i++) lut[i] = i / 255f;
            return lut;
        }

        private static unsafe void ConvertBgraToFloatArrayInPlace(byte* src, int srcStride, float[] result, int w, int h, int imageSize)
        {
            int plane = imageSize * imageSize;

            fixed (float* dest = result)
            fixed (float* lut = _byteToFloatLut)
            {
                float* rPtr = dest;
                float* gPtr = dest + plane;
                float* bPtr = dest + plane * 2;

                for (int y = 0; y < h; y++)
                {
                    byte* row = src + (long)y * srcStride;
                    int rowStart = y * w;

                    int xi = 0;
                    for (int lim = w - 3; xi < lim; xi += 4)
                    {
                        int idx = rowStart + xi;
                        byte* p = row + xi * 4;

                        bPtr[idx] = lut[p[0]];
                        gPtr[idx] = lut[p[1]];
                        rPtr[idx] = lut[p[2]];

                        bPtr[idx + 1] = lut[p[4]];
                        gPtr[idx + 1] = lut[p[5]];
                        rPtr[idx + 1] = lut[p[6]];

                        bPtr[idx + 2] = lut[p[8]];
                        gPtr[idx + 2] = lut[p[9]];
                        rPtr[idx + 2] = lut[p[10]];

                        bPtr[idx + 3] = lut[p[12]];
                        gPtr[idx + 3] = lut[p[13]];
                        rPtr[idx + 3] = lut[p[14]];
                    }
                    for (; xi < w; xi++)
                    {
                        int idx = rowStart + xi;
                        byte* p = row + xi * 4;
                        bPtr[idx] = lut[p[0]];
                        gPtr[idx] = lut[p[1]];
                        rPtr[idx] = lut[p[2]];
                    }
                }
            }
        }

        private bool ConvertCachedFrameToFloat(Rectangle detectionBox, float[] result, bool allowStaleCache, bool needBitmap, out Bitmap? bitmapForSaving)
        {
            bitmapForSaving = null;
            // Single atomic read: a display-change thread may null _cachedFloatArray under _displayLock.
            float[]? cached = _cachedFloatArray;
            if (cached != null &&
                cached.Length == result.Length &&
                _cachedFloatBounds.Equals(detectionBox) &&
                (allowStaleCache || _clock.Elapsed.TotalMilliseconds - _lastFloatMs <= FrameCacheTimeoutMs))
            {
                Array.Copy(cached, result, result.Length);
                if (needBitmap && _cachedFrame != null)
                    bitmapForSaving = _cachedFrame;
                return true;
            }
            return false;
        }

        private void StoreFloatCache(float[] result, Rectangle bounds)
        {
            if (_cachedFloatArray == null || _cachedFloatArray.Length != result.Length)
                _cachedFloatArray = new float[result.Length];
            Array.Copy(result, _cachedFloatArray, result.Length);
            _cachedFloatBounds = bounds;
            _lastFloatMs = _clock.Elapsed.TotalMilliseconds;
        }

        private void UpdateCacheBitmap(Bitmap frame, Rectangle bounds)
        {
            double nowMs = _clock.Elapsed.TotalMilliseconds;
            if (_cachedFrame == null || !_cachedFrameBounds.Equals(bounds) || nowMs - _lastFrameMs > FrameCacheTimeoutMs)
            {
                if (!ReferenceEquals(_cachedFrame, frame))
                    _cachedFrame?.Dispose();
                _cachedFrame = (Bitmap)frame.Clone();
                _cachedFrameBounds = bounds;
            }
            _lastFrameMs = nowMs;
        }

        private Bitmap GetOrCreateSaveBitmap(int w, int h)
        {
            if (_saveBitmap == null || _saveBitmap.Width != w || _saveBitmap.Height != h)
            {
                _saveBitmap?.Dispose();
                _saveBitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            }
            return _saveBitmap;
        }
        #endregion

        #region Dispose
        public void DisposeDxgiResources()
        {
            lock (_displayLock)
            {
                try
                {
                    if (_deskDuplication != null)
                    {
                        try { _deskDuplication.ReleaseFrame(); } catch { }
                    }

                    _deskDuplication?.Dispose();
                    _stagingTex?.Dispose();
                    _wideStagingTex?.Dispose();
                    _dxDevice?.Dispose();
                    _cachedFrame?.Dispose();

                    _deskDuplication = null;
                    _stagingTex = null;
                    _wideStagingTex = null;
                    _hasPreparedDxgiWideFrame = false;
                    _dxDevice = null;
                    _cachedFrame = null;
                }
                catch (Exception ex)
                {
                    LogManager.Log(LogLevel.Error, $"Error disposing DXGI resources: {ex.Message}");
                }
            }
        }

        public void Dispose()
        {
            DisplayManager.DisplayChanged -= OnDisplayChanged;
            DisposeDxgiResources();
            screenCaptureBitmap?.Dispose();
            _saveBitmap?.Dispose();
            _wideCaptureBitmap?.Dispose();
            _screenGrabScratch = null;
            _cachedFloatArray = null;
        }
        #endregion
    }
}
