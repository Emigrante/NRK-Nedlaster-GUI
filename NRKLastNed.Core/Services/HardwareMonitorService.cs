using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace NRKLastNed.Core.Services
{
    /// <summary>
    /// Én måling av systemressurser. Temperaturer er null når de ikke kan leses.
    /// GpuTemperatureIsEstimate er true når integrert GPU mangler egen sensor og brikketemperaturen brukes.
    /// </summary>
    public readonly record struct HardwareSample(
        double CpuUsage,
        double GpuUsage,
        double? CpuTemperature,
        double? GpuTemperature,
        bool GpuTemperatureIsEstimate,
        ulong RamUsedBytes,
        ulong RamTotalBytes);

    public interface IHardwareMonitorService : IDisposable
    {
        double CpuUsage { get; }
        double GpuUsage { get; }
        event EventHandler<HardwareSample>? ValuesUpdated;
        void Start();
        void Stop();

        /// <summary>
        /// Når true hoppes målingene over (f.eks. når vinduet er minimert), uten å stoppe tjenesten.
        /// </summary>
        bool IsPaused { get; set; }
    }

    public sealed class HardwareMonitorService : IHardwareMonitorService
    {
        private readonly int _intervalMs;
        private PeriodicTimer? _timer;
        private readonly CancellationTokenSource _cts = new();
        private Task? _monitorTask;
        private bool _isDisposed;
        private volatile bool _isPaused;
        private volatile bool _resumeBaselinePending;

        public bool IsPaused
        {
            get => _isPaused;
            set
            {
                if (_isPaused == value) return;
                // Første måling etter pausen skal ikke vise snittet over hele pausen
                if (!value) _resumeBaselinePending = true;
                _isPaused = value;
            }
        }

        public double CpuUsage { get; private set; }
        public double GpuUsage { get; private set; }
        public event EventHandler<HardwareSample>? ValuesUpdated;

        // Win32 GetSystemTimes for CPU
        private ulong _lastIdle;
        private ulong _lastKernel;
        private ulong _lastUser;
        private bool _cpuInitialized;

        // PDH for GPU
        private IntPtr _hPdhQuery = IntPtr.Zero;
        private IntPtr _hPdhCounter = IntPtr.Zero;
        private bool _gpuInitialized;

        // Gjenbrukbar buffer for GPU-sampling
        private IntPtr _gpuBuffer = IntPtr.Zero;
        private int _gpuBufferSize;

        // PDH for CPU-temperatur (ACPI termiske soner)
        private IntPtr _hPdhThermalCounter = IntPtr.Zero;
        private IntPtr _thermalBuffer = IntPtr.Zero;
        private int _thermalBufferSize;

        // D3DKMT-adaptere for GPU-temperatur
        private uint[] _gpuAdapters = Array.Empty<uint>();
        private bool _hasDiscreteGpu;

        public HardwareMonitorService(int intervalMs = 2000)
        {
            _intervalMs = intervalMs;
        }

        public void Start()
        {
            if (_monitorTask == null && OperatingSystem.IsWindows())
            {
                _monitorTask = Task.Run(InitializeAndMonitorAsync);
            }
        }

        public void Stop()
        {
            _cts.Cancel();
        }

        private async Task InitializeAndMonitorAsync()
        {
            try
            {
                InitializeCpu();
                InitializeGpu();
                InitializeGpuTemperature();

                _timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_intervalMs));

                await MonitorLoopAsync();
            }
            catch (OperationCanceledException)
            {
                // Normal avsluttelse
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"HardwareMonitorService init error: {ex.Message}");
            }
        }

        private async Task MonitorLoopAsync()
        {
            if (_timer == null) return;

            try
            {
                while (await _timer.WaitForNextTickAsync(_cts.Token))
                {
                    if (_isPaused) continue;

                    if (_resumeBaselinePending)
                    {
                        // Ny basislinje, så neste måling bare dekker de siste sekundene
                        _resumeBaselinePending = false;
                        SampleCpu();
                        if (_gpuInitialized) PdhCollectQueryData(_hPdhQuery);
                        continue;
                    }

                    double cpu = SampleCpu();
                    // SampleGpu må kjøre først, den samler inn PDH-dataene temperaturen leses fra
                    double gpu = SampleGpu();
                    double? cpuTemp = SampleCpuTemperature();
                    double? gpuTemp = SampleGpuTemperature();

                    // Integrert GPU sitter på samme brikke som CPU-en og har ofte ingen egen sensor
                    bool gpuTempIsEstimate = false;
                    if (gpuTemp == null && !_hasDiscreteGpu && cpuTemp != null)
                    {
                        gpuTemp = cpuTemp;
                        gpuTempIsEstimate = true;
                    }

                    var (ramUsed, ramTotal) = SampleMemory();

                    CpuUsage = cpu;
                    GpuUsage = gpu;

                    ValuesUpdated?.Invoke(this, new HardwareSample(cpu, gpu, cpuTemp, gpuTemp, gpuTempIsEstimate, ramUsed, ramTotal));
                }
            }
            catch (OperationCanceledException)
            {
                // Normal avsluttelse
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"HardwareMonitorService error: {ex.Message}");
            }
        }

        #region CPU Monitoring (Win32 GetSystemTimes)

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out ulong lpIdleTime, out ulong lpKernelTime, out ulong lpUserTime);

        private void InitializeCpu()
        {
            try
            {
                if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
                {
                    _lastIdle = idle;
                    _lastKernel = kernel;
                    _lastUser = user;
                    _cpuInitialized = true;
                }
            }
            catch
            {
                _cpuInitialized = false;
            }
        }

        private double SampleCpu()
        {
            try
            {
                if (!GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
                    return 0.0;

                if (!_cpuInitialized)
                {
                    _lastIdle = idle;
                    _lastKernel = kernel;
                    _lastUser = user;
                    _cpuInitialized = true;
                    return 0.0;
                }

                ulong idleDiff = idle - _lastIdle;
                ulong kernelDiff = kernel - _lastKernel;
                ulong userDiff = user - _lastUser;
                ulong totalDiff = kernelDiff + userDiff;

                _lastIdle = idle;
                _lastKernel = kernel;
                _lastUser = user;

                if (totalDiff > 0 && idleDiff <= totalDiff)
                {
                    ulong busy = totalDiff - idleDiff;
                    double pct = (double)busy / totalDiff * 100.0;
                    return Math.Clamp(Math.Round(pct, 1), 0.0, 100.0);
                }
            }
            catch
            {
                // Ignorer midlertidige feil ved måling
            }
            return 0.0;
        }

        #endregion

        #region Minne (Win32 GlobalMemoryStatusEx)

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        private static unsafe (ulong Used, ulong Total) SampleMemory()
        {
            try
            {
                var status = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) };
                if (GlobalMemoryStatusEx(ref status) && status.ullTotalPhys > 0)
                    return (status.ullTotalPhys - status.ullAvailPhys, status.ullTotalPhys);
            }
            catch
            {
                // Ignorer midlertidige feil ved måling
            }
            return (0, 0);
        }

        #endregion

        #region GPU Monitoring (PDH \GPU Engine(*)\Utilization Percentage)

        [DllImport("pdh.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int PdhOpenQuery(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

        [DllImport("pdh.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

        [DllImport("pdh.dll", SetLastError = true)]
        private static extern int PdhCollectQueryData(IntPtr hQuery);

        [DllImport("pdh.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int PdhGetFormattedCounterArrayW(
            IntPtr hCounter,
            uint dwFormat,
            ref uint lpdwBufferSize,
            ref uint lpdwItemCount,
            IntPtr itemBuffer);

        [DllImport("pdh.dll", SetLastError = true)]
        private static extern int PdhCloseQuery(IntPtr hQuery);

        private const uint PDH_FMT_DOUBLE = 0x00000200;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PDH_FMT_COUNTERVALUE_ITEM
        {
            public IntPtr szName;
            public uint CStatus;
            public double doubleValue;
        }

        private void InitializeGpu()
        {
            try
            {
                int status = PdhOpenQuery(null, IntPtr.Zero, out _hPdhQuery);
                if (status != 0) return;

                status = PdhAddEnglishCounterW(_hPdhQuery, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _hPdhCounter);
                if (status != 0)
                {
                    PdhCloseQuery(_hPdhQuery);
                    _hPdhQuery = IntPtr.Zero;
                    _hPdhCounter = IntPtr.Zero;
                    return;
                }

                // Termiske soner (Kelvin). Finnes ikke på alle maskiner.
                if (PdhAddEnglishCounterW(_hPdhQuery, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out _hPdhThermalCounter) != 0)
                    _hPdhThermalCounter = IntPtr.Zero;

                // Første innhenting for å etablere basislinje
                PdhCollectQueryData(_hPdhQuery);
                _gpuInitialized = true;
            }
            catch
            {
                _gpuInitialized = false;
            }
        }

        private IntPtr EnsureGpuBuffer(int requiredSize)
        {
            if (requiredSize <= _gpuBufferSize && _gpuBuffer != IntPtr.Zero)
                return _gpuBuffer;

            if (_gpuBuffer != IntPtr.Zero)
                Marshal.FreeHGlobal(_gpuBuffer);

            // Litt slakk så vi slipper ny allokering hver gang
            int allocSize = requiredSize + (requiredSize >> 2);
            _gpuBuffer = Marshal.AllocHGlobal(allocSize);
            _gpuBufferSize = allocSize;
            return _gpuBuffer;
        }

        private unsafe double SampleGpu()
        {
            if (!_gpuInitialized || _hPdhQuery == IntPtr.Zero || _hPdhCounter == IntPtr.Zero)
                return 0.0;

            try
            {
                int status = PdhCollectQueryData(_hPdhQuery);
                if (status != 0) return 0.0;

                uint bufferSize = 0;
                uint itemCount = 0;
                PdhGetFormattedCounterArrayW(_hPdhCounter, PDH_FMT_DOUBLE, ref bufferSize, ref itemCount, IntPtr.Zero);

                if (bufferSize == 0 || itemCount == 0) return 0.0;

                IntPtr buffer = EnsureGpuBuffer((int)bufferSize);

                status = PdhGetFormattedCounterArrayW(_hPdhCounter, PDH_FMT_DOUBLE, ref bufferSize, ref itemCount, buffer);
                if (status != 0) return 0.0;

                double total = 0.0;
                var items = new ReadOnlySpan<PDH_FMT_COUNTERVALUE_ITEM>((void*)buffer, (int)itemCount);

                // Leser navnet rett fra PDH-bufferet i stedet for å lage en streng per GPU-motor
                // (det er hundrevis av instanser, hvert andre sekund)
                foreach (ref readonly var item in items)
                {
                    if (item.CStatus != 0 || item.doubleValue <= 0.0 || item.szName == IntPtr.Zero)
                        continue;

                    var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((char*)item.szName);
                    if (IsCountedGpuEngine(name))
                        total += item.doubleValue;
                }
                return Math.Clamp(Math.Round(total, 1), 0.0, 100.0);
            }
            catch
            {
                // Ignorer midlertidige feil ved måling
            }
            return 0.0;
        }

        private static bool IsCountedGpuEngine(ReadOnlySpan<char> name)
        {
            int idx = name.LastIndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;

            var type = name[(idx + 8)..];
            return type.StartsWith("3d", StringComparison.OrdinalIgnoreCase) ||
                   type.StartsWith("videodecode", StringComparison.OrdinalIgnoreCase) ||
                   type.StartsWith("videoprocessing", StringComparison.OrdinalIgnoreCase) ||
                   type.StartsWith("compute", StringComparison.OrdinalIgnoreCase) ||
                   type.StartsWith("videoencode", StringComparison.OrdinalIgnoreCase);
        }

        #endregion

        #region Temperatur (PDH termiske soner for CPU, D3DKMT for GPU)

        /// <summary>
        /// Leser høyeste temperatur fra ACPI termiske soner. Verdien kommer i Kelvin.
        /// Krever at PdhCollectQueryData allerede er kjørt for denne syklusen (gjøres i SampleGpu).
        /// </summary>
        private unsafe double? SampleCpuTemperature()
        {
            if (_hPdhThermalCounter == IntPtr.Zero) return null;

            try
            {
                uint bufferSize = 0;
                uint itemCount = 0;
                PdhGetFormattedCounterArrayW(_hPdhThermalCounter, PDH_FMT_DOUBLE, ref bufferSize, ref itemCount, IntPtr.Zero);
                if (bufferSize == 0 || itemCount == 0) return null;

                if (bufferSize > _thermalBufferSize || _thermalBuffer == IntPtr.Zero)
                {
                    if (_thermalBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_thermalBuffer);
                    _thermalBufferSize = (int)bufferSize + ((int)bufferSize >> 2);
                    _thermalBuffer = Marshal.AllocHGlobal(_thermalBufferSize);
                }

                if (PdhGetFormattedCounterArrayW(_hPdhThermalCounter, PDH_FMT_DOUBLE, ref bufferSize, ref itemCount, _thermalBuffer) != 0)
                    return null;

                double maxKelvin = 0.0;
                foreach (ref readonly var item in new ReadOnlySpan<PDH_FMT_COUNTERVALUE_ITEM>((void*)_thermalBuffer, (int)itemCount))
                {
                    if (item.CStatus == 0 && item.doubleValue > maxKelvin)
                        maxKelvin = item.doubleValue;
                }

                double celsius = maxKelvin - 273.15;
                // Noen maskiner rapporterer tullverdier
                return celsius is > 0.0 and < 150.0 ? Math.Round(celsius) : null;
            }
            catch
            {
                return null;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_ADAPTERINFO
        {
            public uint hAdapter;
            public uint AdapterLuidLow;
            public int AdapterLuidHigh;
            public uint NumOfSources;
            public int bPrecisePresentRegionsPreferred;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_ENUMADAPTERS2
        {
            public uint NumAdapters;
            public IntPtr pAdapters;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_QUERYADAPTERINFO
        {
            public uint hAdapter;
            public uint Type;
            public IntPtr pPrivateDriverData;
            public uint PrivateDriverDataSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_ADAPTER_PERFDATA
        {
            public uint PhysicalAdapterIndex;
            public ulong MemoryFrequency;
            public ulong MaxMemoryFrequency;
            public ulong MaxMemoryFrequencyOC;
            public ulong MemoryBandwidth;
            public ulong PCIEBandwidth;
            public uint FanRPM;
            public uint Power;
            public uint Temperature; // Tideler av grader Celsius
            public byte PowerStateOverride;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_CLOSEADAPTER
        {
            public uint hAdapter;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_SEGMENTSIZEINFO
        {
            public ulong DedicatedVideoMemorySize;
            public ulong DedicatedSystemMemorySize;
            public ulong SharedSystemMemorySize;
        }

        private const uint KMTQAITYPE_GETSEGMENTSIZE = 3;
        private const uint KMTQAITYPE_ADAPTERPERFDATA = 62;

        // Integrerte GPU-er har typisk 128–512 MB dedikert minne, dedikerte kort flere GB
        private const ulong DiscreteGpuMinVram = 1UL << 30;

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 pData);

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO pData);

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER pData);

        /// <summary>
        /// Åpner alle grafikkadaptere via D3DKMT (samme kilde som Oppgavebehandling bruker for GPU-temperatur).
        /// Krever WDDM 2.4+ og en driver som rapporterer temperatur.
        /// </summary>
        private void InitializeGpuTemperature()
        {
            try
            {
                var enumData = new D3DKMT_ENUMADAPTERS2();
                if (D3DKMTEnumAdapters2(ref enumData) != 0 || enumData.NumAdapters == 0) return;

                int infoSize = Marshal.SizeOf<D3DKMT_ADAPTERINFO>();
                IntPtr buffer = Marshal.AllocHGlobal(infoSize * (int)enumData.NumAdapters);
                try
                {
                    enumData.pAdapters = buffer;
                    if (D3DKMTEnumAdapters2(ref enumData) != 0) return;

                    var adapters = new uint[enumData.NumAdapters];
                    for (int i = 0; i < adapters.Length; i++)
                        adapters[i] = Marshal.PtrToStructure<D3DKMT_ADAPTERINFO>(IntPtr.Add(buffer, i * infoSize)).hAdapter;
                    _gpuAdapters = adapters;
                    _hasDiscreteGpu = Array.Exists(adapters, a => GetDedicatedVideoMemory(a) >= DiscreteGpuMinVram);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch
            {
                // gdi32 uten D3DKMTEnumAdapters2 (eldre Windows) – temperatur vises ikke
                _gpuAdapters = Array.Empty<uint>();
            }
        }

        private static ulong GetDedicatedVideoMemory(uint adapter)
        {
            int size = Marshal.SizeOf<D3DKMT_SEGMENTSIZEINFO>();
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(new D3DKMT_SEGMENTSIZEINFO(), ptr, false);
                var query = new D3DKMT_QUERYADAPTERINFO
                {
                    hAdapter = adapter,
                    Type = KMTQAITYPE_GETSEGMENTSIZE,
                    pPrivateDriverData = ptr,
                    PrivateDriverDataSize = (uint)size
                };
                return D3DKMTQueryAdapterInfo(ref query) == 0
                    ? Marshal.PtrToStructure<D3DKMT_SEGMENTSIZEINFO>(ptr).DedicatedVideoMemorySize
                    : 0;
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        private unsafe double? SampleGpuTemperature()
        {
            if (_gpuAdapters.Length == 0) return null;

            try
            {
                double max = 0.0;
                foreach (uint adapter in _gpuAdapters)
                {
                    // Ligger på stakken, ingen allokering per måling
                    var perf = new D3DKMT_ADAPTER_PERFDATA();
                    var query = new D3DKMT_QUERYADAPTERINFO
                    {
                        hAdapter = adapter,
                        Type = KMTQAITYPE_ADAPTERPERFDATA,
                        pPrivateDriverData = (IntPtr)(&perf),
                        PrivateDriverDataSize = (uint)sizeof(D3DKMT_ADAPTER_PERFDATA)
                    };
                    if (D3DKMTQueryAdapterInfo(ref query) != 0) continue;

                    double celsius = perf.Temperature / 10.0;
                    if (celsius > max && celsius < 150.0) max = celsius;
                }
                return max > 0.0 ? Math.Round(max) : null;
            }
            catch
            {
                return null;
            }
        }

        #endregion

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            try
            {
                _cts.Cancel();
                // Løkken må være ute før vi frigjør bufferne den bruker
                _monitorTask?.Wait(1000);
                _cts.Dispose();
            }
            catch { }

            _timer?.Dispose();

            if (_gpuBuffer != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(_gpuBuffer); } catch { }
                _gpuBuffer = IntPtr.Zero;
                _gpuBufferSize = 0;
            }

            if (_thermalBuffer != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(_thermalBuffer); } catch { }
                _thermalBuffer = IntPtr.Zero;
                _thermalBufferSize = 0;
            }

            if (_hPdhQuery != IntPtr.Zero)
            {
                try { PdhCloseQuery(_hPdhQuery); } catch { }
                _hPdhQuery = IntPtr.Zero;
                _hPdhCounter = IntPtr.Zero;
                _hPdhThermalCounter = IntPtr.Zero;
            }

            foreach (uint adapter in _gpuAdapters)
            {
                try
                {
                    var close = new D3DKMT_CLOSEADAPTER { hAdapter = adapter };
                    D3DKMTCloseAdapter(ref close);
                }
                catch { }
            }
            _gpuAdapters = Array.Empty<uint>();
        }
    }
}
