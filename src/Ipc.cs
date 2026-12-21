using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace UsbGuard
{
    internal static class IpcProtocol
    {
        public const string PipeName = "UsbGuard.Control.v1";

        public const string Status = "STATUS";
        public const string Block = "BLOCK";
        public const string Unblock = "UNBLOCK";
        public const string Ping = "PING";

        public const string Ok = "OK";
        public const string Err = "ERR";
    }

    /// <summary>
    /// Именованный канал, доступный только SYSTEM и локальным администраторам.
    /// Обычный пользователь не может отправить команду разблокировки.
    /// </summary>
    internal sealed class IpcServer
    {
        private readonly Func<string, string> _handler;
        private Thread _thread;
        private volatile bool _running;

        public IpcServer(Func<string, string> handler)
        {
            _handler = handler;
        }

        private static PipeSecurity CreateSecurity()
        {
            PipeSecurity security = new PipeSecurity();
            SecurityIdentifier system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(admins, PipeAccessRights.FullControl, AccessControlType.Allow));
            return security;
        }

        public void Start()
        {
            _running = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "UsbGuard.Ipc";
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;
            try
            {
                using (NamedPipeClientStream dummy = new NamedPipeClientStream(".", IpcProtocol.PipeName,
                    PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification))
                {
                    dummy.Connect(300);
                }
            }
            catch
            {
            }
            try { if (_thread != null) _thread.Join(3000); } catch { }
        }

        private void Loop()
        {
            while (_running)
            {
                NamedPipeServerStream server = null;
                try
                {
                    server = new NamedPipeServerStream(IpcProtocol.PipeName, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.None, 4096, 4096, CreateSecurity());
                    server.WaitForConnection();
                    if (!_running) break;
                    Handle(server);
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                    Thread.Sleep(200);
                }
                finally
                {
                    if (server != null)
                    {
                        try { server.Dispose(); } catch { }
                    }
                }
            }
        }

        private void Handle(Stream stream)
        {
            string response;
            try
            {
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true))
                using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, true))
                {
                    writer.AutoFlush = true;
                    string request = reader.ReadLine();
                    response = _handler == null ? IpcProtocol.Err + " NOHANDLER" : _handler(request == null ? string.Empty : request.Trim().ToUpperInvariant());
                    writer.WriteLine(response);
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }
    }

    internal static class IpcClient
    {
        /// <summary>Отправляет команду службе. Возвращает null, если служба недоступна.</summary>
        public static string Send(string command, int timeoutMs)
        {
            try
            {
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", IpcProtocol.PipeName,
                    PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification))
                {
                    client.Connect(timeoutMs);

                    string result = null;
                    Exception failure = null;

                    Thread worker = new Thread(delegate()
                    {
                        try
                        {
                            using (StreamWriter writer = new StreamWriter(client, new UTF8Encoding(false), 512, true))
                            using (StreamReader reader = new StreamReader(client, Encoding.UTF8, false, 512, true))
                            {
                                writer.AutoFlush = true;
                                writer.WriteLine(command);
                                result = reader.ReadLine();
                            }
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                        }
                    });
                    worker.IsBackground = true;
                    worker.Start();

                    if (!worker.Join(timeoutMs))
                        throw new TimeoutException("Служба «" + Installer.Brand + "» не ответила вовремя.");

                    if (failure != null) throw failure;
                    return result;
                }
            }
            catch (TimeoutException)
            {
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
