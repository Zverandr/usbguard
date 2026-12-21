using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace UsbGuard
{
    /// <summary>
    /// Работа с конкретными USB-устройствами через диспетчер устройств (CfgMgr32).
    /// Блокируются только устройства класса Mass Storage (08). HID (03), видео (0E),
    /// аудио (01), принтеры (07) и все прочие классы не трогаются никогда.
    /// </summary>
    internal static class UsbDevices
    {
        private const string EnumPath = @"SYSTEM\CurrentControlSet\Enum\";

        private static readonly object Sync = new object();
        private static readonly HashSet<string> Reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static string[] GetUsbInstanceIds()
        {
            List<string> result = new List<string>();
            try
            {
                int flags = Native.CM_GETIDLIST_FILTER_ENUMERATOR | Native.CM_GETIDLIST_FILTER_PRESENT;
                int length = 0;
                if (Native.CM_Get_Device_ID_List_SizeW(out length, "USB", flags) != Native.CR_SUCCESS || length <= 0)
                    return result.ToArray();

                char[] buffer = new char[length];
                if (Native.CM_Get_Device_ID_ListW("USB", buffer, buffer.Length, flags) != Native.CR_SUCCESS)
                    return result.ToArray();

                string[] parts = new string(buffer).Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string id in parts)
                {
                    if (id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)) result.Add(id);
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
            return result.ToArray();
        }

        /// <summary>Читает Service и CompatibleIDs устройства напрямую из ветки Enum.</summary>
        private static void ReadDeviceInfo(string instanceId, out string service, out string[] compatibleIds)
        {
            service = null;
            compatibleIds = null;
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(EnumPath + instanceId))
                {
                    if (key == null) return;
                    service = key.GetValue("Service") as string;
                    compatibleIds = key.GetValue("CompatibleIDs") as string[];
                    if (compatibleIds == null)
                    {
                        string single = key.GetValue("CompatibleIDs") as string;
                        if (single != null) compatibleIds = new string[] { single };
                    }
                }
            }
            catch
            {
            }
        }

        private static bool ContainsClass(string[] ids, string usbClass)
        {
            if (ids == null) return false;
            foreach (string id in ids)
            {
                if (id != null && id.StartsWith(usbClass, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>Устройство хранения? Строгие исключения по остальным классам USB.</summary>
        public static bool IsMassStorage(string service, string[] compatibleIds)
        {
            if (ContainsClass(compatibleIds, "USB\\Class_03")) return false; // HID: мышь, клавиатура
            if (ContainsClass(compatibleIds, "USB\\Class_0E")) return false; // UVC: веб-камера
            if (ContainsClass(compatibleIds, "USB\\Class_01")) return false; // Audio
            if (ContainsClass(compatibleIds, "USB\\Class_07")) return false; // Printer
            if (ContainsClass(compatibleIds, "USB\\Class_02")) return false; // CDC (модемы, COM)
            if (ContainsClass(compatibleIds, "USB\\Class_0A")) return false; // CDC-Data

            if (!string.IsNullOrEmpty(service) && service.Equals("USBSTOR", StringComparison.OrdinalIgnoreCase)) return true;
            if (ContainsClass(compatibleIds, "USB\\Class_08")) return true;
            return false;
        }

        /// <summary>
        /// Приводит состояние устройств в соответствие с политикой.
        /// block=true  - все присутствующие накопители выключаются;
        /// block=false - ранее выключенные накопители включаются обратно.
        /// Возвращает количество изменённых устройств.
        /// </summary>
        public static int Apply(bool block)
        {
            int changed = 0;
            lock (Sync)
            {
                foreach (string id in GetUsbInstanceIds())
                {
                    uint devInst;
                    if (Native.CM_Locate_DevNodeW(out devInst, id, Native.CM_LOCATE_DEVNODE_NORMAL) != Native.CR_SUCCESS)
                        continue;

                    string service;
                    string[] compatibleIds;
                    ReadDeviceInfo(id, out service, out compatibleIds);
                    if (!IsMassStorage(service, compatibleIds)) continue;

                    uint status, problem;
                    if (Native.CM_Get_DevNode_Status(out status, out problem, devInst, 0) != Native.CR_SUCCESS) continue;

                    bool disabled = (status & Native.DN_HAS_PROBLEM) != 0 && problem == Native.CM_PROB_DISABLED;
                    // Код 22 = CM_PROB_DISABLED - устройство выключено нами или вручную.

                    if (block)
                    {
                        if (disabled) continue;
                        int cr = Native.CM_Disable_DevNode(devInst, 0);
                        if (cr == Native.CR_SUCCESS)
                        {
                            changed++;
                            Logger.Info("USB-накопитель отключён: " + id);
                        }
                        else if (Reported.Add(id))
                        {
                            Logger.Warn(string.Format("Не удалось отключить {0} (CONFIGRET={1})", id, cr));
                        }
                    }
                    else
                    {
                        if (disabled)
                        {
                            if (Native.CM_Enable_DevNode(devInst, 0) == Native.CR_SUCCESS)
                            {
                                changed++;
                                Logger.Info("USB-накопитель включён: " + id);
                            }
                        }
                        else if ((status & Native.DN_HAS_PROBLEM) != 0 &&
                                 (problem == Native.CM_PROB_FAILED_START || problem == Native.CM_PROB_FAILED_INSTALL))
                        {
                            // Драйвер не стартовал из-за Start=4: один раз пробуем перезапустить узел.
                            if (Reported.Add(id))
                            {
                                Native.CM_Enable_DevNode(devInst, 0);
                                Native.CM_Reenumerate_DevNode(devInst, 0);
                            }
                        }
                    }
                }
            }
            return changed;
        }

        public static void Forget()
        {
            lock (Sync) Reported.Clear();
        }

        /// <summary>Диагностика: краткая сводка по USB-устройствам.</summary>
        public static string[] DescribeAll()
        {
            List<string> lines = new List<string>();
            foreach (string id in GetUsbInstanceIds())
            {
                string service;
                string[] compatibleIds;
                ReadDeviceInfo(id, out service, out compatibleIds);
                uint devInst, status = 0, problem = 0;
                Native.CM_Locate_DevNodeW(out devInst, id, Native.CM_LOCATE_DEVNODE_NORMAL);
                Native.CM_Get_DevNode_Status(out status, out problem, devInst, 0);
                string compat = compatibleIds == null ? "" : string.Join(";", compatibleIds);
                lines.Add(string.Format("{0} | service={1} | problem={2} | storage={3} | {4}",
                    id, service, problem, IsMassStorage(service, compatibleIds), compat));
            }
            return lines.ToArray();
        }
    }
}
