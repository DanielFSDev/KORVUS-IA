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

        private Bitmap? _saveBitmap;

        private static readonly Stopwatch _clock = Stopwatch.StartNew();
        private const double FrameCacheTimeoutMs = 15.0;

        private float[]? _cachedFloatArray;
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
            }
            LogManager.Log(LogLevel.Info, "Display change detected. DirectX resources will be reinitialized.");
        }

        public void HandlePendingDisplayChanges()
        {
            lock (_displayLock)
            {
                if (!_displayChangesPending) return;

                try
                {
                    InitializeDxgiDuplication();
                    _displayChangesPending = false;
                }
                catch (Exception ex)
                {
                    LogManager.Log(LogLevel.Error, $"Failed to handle pending display change: {ex.Message}");
                }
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

        public bool CaptureToFloat(Rectangle detectionBox, float[] result, int imageSize, bool allowStaleCache, bool needBitmap, out Bitmap? bitmapForSaving)
        {
            bitmapForSaving = null;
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
                return DirectXToFloat(detectionBox, result, imageSize, allowStaleCache, needBitmap, out bitmapForSaving);

            return GdiToFloat(detectionBox, result, imageSize, needBitmap, out bitmapForSaving);
        }

        private unsafe bool DirectXToFloat(Rectangle detectionBox, float[] result, int imageSize, bool allowStaleCache, bool needBitmap, out Bitmap? bitmapForSaving)
        {
            bitmapForSaving = null;
            int w = detectionBox.Width;
            int h = detectionBox.Height;
            bool frameAcquired = false;
            IDXGIResource? desktopResource = null;

            try
            {
                lock (_displayLock)
                {
                    if (_displayChangesPending)
                    {
                        InitializeDxgiDuplication();
                        _displayChangesPending = false;
                    }
                }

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

                int timeout = _consecutiveFailures > 0 ? 5 : 1;
                var result3 = _deskDuplication!.AcquireNextFrame((uint)timeout, out var frameInfo, out desktopResource);

                if (result3 == Vortice.DXGI.ResultCode.WaitTimeout)
                {

                    _consecutiveFailures = 0;
                    return ConvertCachedFrameToFloat(detectionBox, result, allowStaleCache, needBitmap, out bitmapForSaving);
                }
                else if (result3 == Vortice.DXGI.ResultCode.DeviceRemoved || result3 == Vortice.DXGI.ResultCode.AccessLost)
                {
                    _consecutiveFailures++;
                    if (_consecutiveFailures >= MAX_CONSECUTIVE_FAILURES)
                        lock (_displayLock) { _displayChangesPending = true; }
                    return ConvertCachedFrameToFloat(detectionBox, result, allowStaleCache, needBitmap, out bitmapForSaving);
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
                    int relLeft = detectionBox.Left - DisplayManager.ScreenLeft;
                    int relTop = detectionBox.Top - DisplayManager.ScreenTop;
                    int relRight = relLeft + w;
                    int relBottom = relTop + h;

                    int srcLeft = Math.Max(relLeft, 0);
                    int srcTop = Math.Max(relTop, 0);
                    int srcRight = Math.Min(relRight, DisplayManager.ScreenWidth);
                    int srcBottom = Math.Min(relBottom, DisplayManager.ScreenHeight);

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
                            bitmapForSaving = bmp;
                            UpdateCacheBitmap(bmp, detectionBox);
                        }
                    }
                    finally
                    {
                        _dxDevice.ImmediateContext.Unmap(_stagingTex, 0);
                    }
                }

                StoreFloatCache(result, detectionBox);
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

        private unsafe bool GdiToFloat(Rectangle detectionBox, float[] result, int imageSize, bool needBitmap, out Bitmap? bitmapForSaving)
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
                    bitmapForSaving = screenCaptureBitmap;
                    UpdateCacheBitmap(screenCaptureBitmap, detectionBox);
                }

                StoreFloatCache(result, detectionBox);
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
            float[] tmp = new float[3 * w * w];
            if (CaptureToFloat(detectionBox, tmp, w, allowStaleCache, needBitmap: true, out Bitmap? bmp))
                return bmp;
            return null;
        }
        #endregion

        #region Conversion + caching
        private static float[] CreateByteToFloatLut()
        {
            var lut = new float[256];
            for (int i = 0; i < 256; i++) lut[i] = i / 255f;
            return lut;
        }

        private static unsafe void ConvertBgraToFloatArrayInPlace(byte* src, int srcStride, float[] result, int w, int h, int imageSize)
        {
            int plane = imageSize * imageSize;
            bool thirdPerson = AimSettings.ThirdPersonSupport;
            int maskW = thirdPerson ? w / 2 : 0;
            int maskH = thirdPerson ? h / 2 : 0;
            int maskStartY = h - maskH;

            fixed (float* dest = result)
            {
                float* rPtr = dest;
                float* gPtr = dest + plane;
                float* bPtr = dest + plane * 2;

                for (int y = 0; y < h; y++)
                {
                    byte* row = src + (long)y * srcStride;
                    int rowStart = y * w;

                    if (thirdPerson && y >= maskStartY)
                    {
                        for (int x = 0; x < maskW; x++)
                        {
                            int idx = rowStart + x;
                            bPtr[idx] = 0f; gPtr[idx] = 0f; rPtr[idx] = 0f;
                        }
                        for (int x = maskW; x < w; x++)
                        {
                            int idx = rowStart + x;
                            byte* p = row + x * 4;
                            bPtr[idx] = _byteToFloatLut[p[0]];
                            gPtr[idx] = _byteToFloatLut[p[1]];
                            rPtr[idx] = _byteToFloatLut[p[2]];
                        }
                        continue;
                    }

                    int xi = 0;
                    for (int lim = w - 3; xi < lim; xi += 4)
                    {
                        int idx = rowStart + xi;
                        byte* p = row + xi * 4;

                        bPtr[idx] = _byteToFloatLut[p[0]];
                        gPtr[idx] = _byteToFloatLut[p[1]];
                        rPtr[idx] = _byteToFloatLut[p[2]];

                        bPtr[idx + 1] = _byteToFloatLut[p[4]];
                        gPtr[idx + 1] = _byteToFloatLut[p[5]];
                        rPtr[idx + 1] = _byteToFloatLut[p[6]];

                        bPtr[idx + 2] = _byteToFloatLut[p[8]];
                        gPtr[idx + 2] = _byteToFloatLut[p[9]];
                        rPtr[idx + 2] = _byteToFloatLut[p[10]];

                        bPtr[idx + 3] = _byteToFloatLut[p[12]];
                        gPtr[idx + 3] = _byteToFloatLut[p[13]];
                        rPtr[idx + 3] = _byteToFloatLut[p[14]];
                    }
                    for (; xi < w; xi++)
                    {
                        int idx = rowStart + xi;
                        byte* p = row + xi * 4;
                        bPtr[idx] = _byteToFloatLut[p[0]];
                        gPtr[idx] = _byteToFloatLut[p[1]];
                        rPtr[idx] = _byteToFloatLut[p[2]];
                    }
                }
            }
        }

        private bool ConvertCachedFrameToFloat(Rectangle detectionBox, float[] result, bool allowStaleCache, bool needBitmap, out Bitmap? bitmapForSaving)
        {
            bitmapForSaving = null;
            if (_cachedFloatArray != null &&
                _cachedFloatBounds.Equals(detectionBox) &&
                (allowStaleCache || _clock.Elapsed.TotalMilliseconds - _lastFloatMs <= FrameCacheTimeoutMs))
            {
                Array.Copy(_cachedFloatArray, result, result.Length);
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
                    _dxDevice?.Dispose();
                    _cachedFrame?.Dispose();

                    _deskDuplication = null;
                    _stagingTex = null;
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
        }
        #endregion
    }
}
