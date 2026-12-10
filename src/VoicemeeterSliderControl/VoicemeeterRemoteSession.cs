using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace VoicemeeterSliderControl;

public sealed class VoicemeeterRemoteSession : IDisposable
{
    private const int LoginEngineNotRunning = 1;
    private const int LoginAlreadyLoggedIn = -2;

    private readonly object _sync = new();

    private IntPtr _library;
    private LoginDelegate _login;
    private LogoutDelegate _logout;
    private RunVoicemeeterDelegate _runVoicemeeter;
    private GetVoicemeeterTypeDelegate _getVoicemeeterType;
    private GetParameterStringDelegate _getParameterString;
    private SetParametersDelegate _setParameters;

    private bool _loggedIn;
    private bool _disposed;

    public string DllPath { get; }
    public int VoicemeeterType { get; private set; }

    private VoicemeeterRemoteSession(string dllPath)
    {
        DllPath = dllPath;

        IntPtr library = NativeLibrary.Load(dllPath);

        try
        {
            _login = LoadExport<LoginDelegate>(library, "VBVMR_Login");
            _logout = LoadExport<LogoutDelegate>(library, "VBVMR_Logout");
            _runVoicemeeter = LoadExport<RunVoicemeeterDelegate>(
                library,
                "VBVMR_RunVoicemeeter");
            _getVoicemeeterType = LoadExport<GetVoicemeeterTypeDelegate>(
                library,
                "VBVMR_GetVoicemeeterType");
            _getParameterString = LoadExport<GetParameterStringDelegate>(
                library,
                "VBVMR_GetParameterStringW");
            _setParameters = LoadExport<SetParametersDelegate>(
                library,
                "VBVMR_SetParametersW");

            _library = library;
        }
        catch
        {
            NativeLibrary.Free(library);
            throw;
        }
    }

    public static VoicemeeterRemoteSession Connect(
        int requestedType,
        TimeSpan? startupTimeout = null)
    {
        string dllPath = VoicemeeterInstallLocator.FindRemoteApiDll();
        var session = new VoicemeeterRemoteSession(dllPath);

        try
        {
            session.Initialize(
                requestedType,
                startupTimeout ?? TimeSpan.FromSeconds(15));

            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public string GetTextParameter(string parameterName)
    {
        if (string.IsNullOrWhiteSpace(parameterName))
            throw new ArgumentException(
                "Имя параметра VoiceMeeter не может быть пустым.",
                nameof(parameterName));

        lock (_sync)
        {
            ThrowIfDisposed();

            var buffer = new StringBuilder(512);
            int result = _getParameterString(parameterName, buffer);

            if (result == 0)
                return buffer.ToString();

            if (result == -3)
                return string.Empty;

            throw CreateApiException(
                "VBVMR_GetParameterStringW",
                result);
        }
    }

    public void SetParameters(string parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters))
            throw new ArgumentException(
                "Список параметров VoiceMeeter не может быть пустым.",
                nameof(parameters));

        lock (_sync)
        {
            ThrowIfDisposed();

            int result = _setParameters(parameters);

            if (result != 0)
                throw CreateApiException(
                    "VBVMR_SetParametersW",
                    result);
        }
    }

    private void Initialize(
        int requestedType,
        TimeSpan startupTimeout)
    {
        int loginResult = _login();

        if (loginResult < 0 && loginResult != LoginAlreadyLoggedIn)
        {
            throw CreateApiException(
                "VBVMR_Login",
                loginResult);
        }

        _loggedIn = true;

        if (loginResult == LoginEngineNotRunning)
        {
            int runResult = _runVoicemeeter(requestedType);

            if (runResult != 0)
            {
                throw new InvalidOperationException(
                    runResult == -1
                        ? "Remote API не смог запустить VoiceMeeter: приложение не найдено."
                        : $"VBVMR_RunVoicemeeter завершился с кодом {runResult}.");
            }

            VoicemeeterType = WaitForEngine(requestedType, startupTimeout);
        }
        else
        {
            VoicemeeterType = ReadVoicemeeterType();
        }

        if (!IsCompatibleType(requestedType, VoicemeeterType))
        {
            throw new InvalidOperationException(
                $"Обнаружен VoiceMeeter с типом {VoicemeeterType}, " +
                $"но приложение ожидает тип {requestedType}. " +
                "Запусти нужную редакцию VoiceMeeter и повтори запуск.");
        }
    }

    private int WaitForEngine(
        int requestedType,
        TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        int lastResult = int.MinValue;
        int lastType = 0;

        while (DateTime.UtcNow < deadline)
        {
            int type = 0;
            lastResult = _getVoicemeeterType(ref type);
            lastType = type;

            if (lastResult == 0 && type > 0)
            {
                if (!IsCompatibleType(requestedType, type))
                {
                    throw new InvalidOperationException(
                        $"После запуска обнаружена редакция VoiceMeeter с типом {type}, " +
                        $"ожидался тип {requestedType}.");
                }

                return type;
            }

            Thread.Sleep(250);
        }

        throw new TimeoutException(
            $"VoiceMeeter не запустил аудиодвижок за {timeout.TotalSeconds:0} сек. " +
            $"Последний ответ API: {lastResult}, тип: {lastType}.");
    }

    private int ReadVoicemeeterType()
    {
        int type = 0;
        int result = _getVoicemeeterType(ref type);

        if (result != 0)
        {
            throw CreateApiException(
                "VBVMR_GetVoicemeeterType",
                result);
        }

        if (type <= 0)
        {
            throw new InvalidOperationException(
                "Remote API подключился, но не вернул тип запущенного VoiceMeeter.");
        }

        return type;
    }

    private static bool IsCompatibleType(
        int requestedType,
        int actualType)
    {
        // VoiceMeeter reports type 6 for the x64 Potato variant on supported builds.
        return requestedType == 3
            ? actualType == 3 || actualType == 6
            : actualType == requestedType;
    }

    private static T LoadExport<T>(
        IntPtr library,
        string exportName) where T : Delegate
    {
        IntPtr address = NativeLibrary.GetExport(library, exportName);
        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    private static InvalidOperationException CreateApiException(
        string function,
        int result)
    {
        string explanation = result switch
        {
            -1 => "ошибка параметра или вызова API",
            -2 => "Remote API не подключён к VoiceMeeter",
            -3 => "параметр не найден",
            -5 => "несовпадение структуры данных",
            _ => "неизвестная ошибка Remote API"
        };

        return new InvalidOperationException(
            $"{function}: {explanation} (код {result}).");
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(
                nameof(VoicemeeterRemoteSession));
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;

            if (_loggedIn)
            {
                try
                {
                    int result = _logout();

                    if (result != 0)
                        AppLog.Warning(
                            $"VBVMR_Logout завершился с кодом {result}.");
                }
                catch (Exception ex)
                {
                    AppLog.Error("Ошибка при отключении от VoiceMeeter Remote API.", ex);
                }

                _loggedIn = false;
            }

            if (_library != IntPtr.Zero)
            {
                NativeLibrary.Free(_library);
                _library = IntPtr.Zero;
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int LoginDelegate();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int LogoutDelegate();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RunVoicemeeterDelegate(int type);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetVoicemeeterTypeDelegate(ref int type);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetParameterStringDelegate(
        [MarshalAs(UnmanagedType.LPStr)] string parameterName,
        [MarshalAs(UnmanagedType.LPWStr)] StringBuilder value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetParametersDelegate(
        [MarshalAs(UnmanagedType.LPWStr)] string parameters);
}
