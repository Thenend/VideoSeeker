using System.Runtime.InteropServices;

namespace VideoSeeker.App;

/// <summary>
/// Cuadro de valoración de la Microsoft Store (StoreContext.RequestRateAndReviewAppAsync) llamado a mano por COM, sin
/// las proyecciones de WinRT del SDK de Windows: esas añadirían unos 25 MB a la app para una sola llamada. Solo sirve
/// instalada como paquete (<see cref="Packaged.IsPackaged"/>); el cuadro es de Windows, en el idioma de Windows. Sin
/// identidad de paquete, Windows (Windows.ApplicationModel.Store.dll) tumba el proceso con un acceso a memoria no válido
/// poco después de la llamada, también con las proyecciones oficiales (probado el 30 de noviembre de 2026): no llamarlo
/// nunca desde la versión portable.
/// Interfaces y orden de sus métodos: windows.services.store.h y shobjidl_core.h del SDK de Windows.
/// </summary>
internal static partial class StoreRating
{
    /// <summary>StoreRateAndReviewStatus, y Failed si la llamada no llegó a hacerse.</summary>
    public enum Outcome { Succeeded = 0, CanceledByUser = 1, NetworkError = 2, Error = 3, Failed = -1 }

    private static readonly Guid IidStoreContextStatics = new("9c06ee5f-15c0-4e72-9330-d6191cebd19c");
    private static readonly Guid IidStoreContext4 = new("af9c6f69-bea1-4bf4-8e74-ae03e206c6b0");
    private static readonly Guid IidInitializeWithWindow = new("3e68d4bd-7135-4d10-8018-9fb6d9f33fa1");
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    private const string StoreContextClass = "Windows.Services.Store.StoreContext";

    /// <summary>
    /// Pide a la Store su cuadro de valoración sobre la ventana <paramref name="owner"/> y espera a que se cierre.
    /// Devuelve cómo acabó y el HRESULT del error si lo hubo. Hay que llamarlo desde el hilo de la interfaz.
    /// </summary>
    public static async Task<(Outcome Outcome, int Error)> RequestAsync(IntPtr owner)
    {
        IntPtr operation = IntPtr.Zero, info = IntPtr.Zero;
        try
        {
            var hr = Start(owner, out operation);
            if (hr < 0)
                return (Outcome.Failed, hr);
            hr = Marshal.QueryInterface(operation, IidAsyncInfo, out info);
            if (hr < 0)
                return (Outcome.Failed, hr);
            // AsyncStatus: 0 en curso, 1 terminada, 2 cancelada, 3 con error. Mientras el cuadro está abierto, en curso.
            int status;
            while ((status = Call<int>(info, 7)) == 0)
                await Task.Delay(500);
            if (status != 1)
                return (Outcome.Failed, status == 3 ? Call<int>(info, 8) : 0);
            hr = GetResults(operation, out var result);
            if (hr < 0)
                return (Outcome.Failed, hr);
            try
            {
                return ((Outcome)Call<int>(result, 9), Call<int>(result, 6));
            }
            finally
            {
                Marshal.Release(result);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return (Outcome.Failed, e.HResult);
        }
        finally
        {
            if (info != IntPtr.Zero)
                Marshal.Release(info);
            if (operation != IntPtr.Zero)
                Marshal.Release(operation);
        }
    }

    // StoreContext.GetDefault(), con la ventana como dueña del cuadro (las apps de escritorio tienen que decirla), y
    // RequestRateAndReviewAppAsync(), que devuelve la operación en curso.
    private static unsafe int Start(IntPtr owner, out IntPtr operation)
    {
        operation = IntPtr.Zero;
        IntPtr className = IntPtr.Zero, statics = IntPtr.Zero, context = IntPtr.Zero, init = IntPtr.Zero, context4 = IntPtr.Zero;
        try
        {
            var hr = WindowsCreateString(StoreContextClass, (uint)StoreContextClass.Length, out className);
            if (hr < 0)
                return hr;
            hr = RoGetActivationFactory(className, IidStoreContextStatics, out statics);
            if (hr < 0)
                return hr;
            IntPtr value;
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtable(statics)[6])(statics, &value);
            if (hr < 0)
                return hr;
            context = value;
            hr = Marshal.QueryInterface(context, IidInitializeWithWindow, out init);
            if (hr < 0)
                return hr;
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Vtable(init)[3])(init, owner);
            if (hr < 0)
                return hr;
            hr = Marshal.QueryInterface(context, IidStoreContext4, out context4);
            if (hr < 0)
                return hr;
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtable(context4)[6])(context4, &value);
            if (hr >= 0)
                operation = value;
            return hr;
        }
        finally
        {
            foreach (var p in new[] { context4, init, context, statics })
                if (p != IntPtr.Zero)
                    Marshal.Release(p);
            if (className != IntPtr.Zero)
                WindowsDeleteString(className);
        }
    }

    // IAsyncOperation<StoreRateAndReviewResult>.GetResults().
    private static unsafe int GetResults(IntPtr operation, out IntPtr result)
    {
        IntPtr value;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtable(operation)[8])(operation, &value);
        result = hr < 0 ? IntPtr.Zero : value;
        return hr;
    }

    private static unsafe void** Vtable(IntPtr instance) => *(void***)instance;

    // Lee una propiedad de 32 bits (método get_X en la posición slot de la tabla); 0 si falla.
    private static unsafe T Call<T>(IntPtr instance, int slot) where T : unmanaged
    {
        T value = default;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, T*, int>)Vtable(instance)[slot])(instance, &value);
        return hr < 0 ? default : value;
    }

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(IntPtr hstring);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(IntPtr activatableClassId, in Guid iid, out IntPtr factory);
}
