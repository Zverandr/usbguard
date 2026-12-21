using System;
using Microsoft.Win32;

namespace UsbGuard
{
    internal static class StateStore
    {
        private const string KeyPath = @"SOFTWARE\UsbGuard";
        private const string ValueName = "Blocked";

        public static bool IsBlocked()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(KeyPath))
                {
                    if (key != null)
                    {
                        object value = key.GetValue(ValueName);
                        if (value is int) return ((int)value) != 0;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
            return UsbPolicy.InferBlocked();
        }

        public static void SetBlocked(bool blocked)
        {
            using (RegistryKey key = Registry.LocalMachine.CreateSubKey(KeyPath))
            {
                if (key == null) throw new InvalidOperationException("Не удалось открыть ключ HKLM\\" + KeyPath);
                key.SetValue(ValueName, blocked ? 1 : 0, RegistryValueKind.DWord);
            }
        }
    }

    /// <summary>Реализация самой блокировки USB-накопителей.</summary>
    internal static class UsbPolicy
    {
        private const string UsbStorPath = @"SYSTEM\CurrentControlSet\Services\USBSTOR";
        private const string RemovablePath = @"SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices";
        // Класс "Removable" (флешки, кард-ридеры). CD/DVD и дискеты не затрагиваются.
        private const string RemovableClassGuid = "{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}";

        public const int StartEnabled = 3;   // SERVICE_DEMAND_START
        public const int StartDisabled = 4;  // SERVICE_DISABLED

        /// <summary>Если Windows загружена с USB-диска, блокировка выключит систему — запрещаем.</summary>
        public static bool IsBootFromUsb()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control"))
                {
                    if (key == null) return false;
                    string value = key.GetValue("SystemBootDevice") as string;
                    return value != null && value.StartsWith("usbstor", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool InferBlocked()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(UsbStorPath))
                {
                    if (key == null) return false;
                    object value = key.GetValue("Start");
                    if (value is int) return ((int)value) == StartDisabled;
                }
            }
            catch
            {
            }
            return false;
        }

        /// <summary>Применяет политику. Возвращает true, если что-то реально изменилось.</summary>
        /// <param name="blocked">Требуемое состояние.</param>
        /// <param name="touchDevices">Выполнять ли проход по конкретным устройствам.</param>
        public static bool Enforce(bool blocked, bool touchDevices)
        {
            if (blocked && IsBootFromUsb())
                throw new InvalidOperationException(
                    "Windows загружена с USB-накопителя. Блокировка выключит систему, операция отменена.");

            bool changed = false;
            changed |= SetUsbStorStart(blocked ? StartDisabled : StartEnabled);
            changed |= SetRemovableDeny(blocked);
            if (touchDevices) UsbDevices.Apply(blocked);
            return changed;
        }

        /// <summary>Тихо применяет политику, ошибки пишет в лог.</summary>
        public static bool EnforceSafe(bool blocked, bool touchDevices)
        {
            try
            {
                return Enforce(blocked, touchDevices);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                return false;
            }
        }

        private static bool SetUsbStorStart(int desired)
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(UsbStorPath, true))
            {
                if (key == null)
                {
                    if (desired != StartDisabled) return false;

                    using (RegistryKey created = Registry.LocalMachine.CreateSubKey(UsbStorPath))
                    {
                        if (created == null) throw new InvalidOperationException("Не удалось создать ключ USBSTOR.");
                        created.SetValue("Type", 1, RegistryValueKind.DWord);
                        created.SetValue("Start", StartDisabled, RegistryValueKind.DWord);
                        created.SetValue("ErrorControl", 3, RegistryValueKind.DWord);
                        created.SetValue("ImagePath", @"\SystemRoot\System32\drivers\USBSTOR.SYS", RegistryValueKind.ExpandString);
                        created.SetValue("DisplayName", "USB Mass Storage Driver", RegistryValueKind.String);
                    }
                    Logger.Info("Создан ключ USBSTOR, драйвер накопителей отключён (Start=4).");
                    return true;
                }

                object current = key.GetValue("Start");
                if (current is int && ((int)current) == desired) return false;

                key.SetValue("Start", desired, RegistryValueKind.DWord);
                Logger.Info(string.Format("USBSTOR Start = {0}", desired));
                return true;
            }
        }

        private static bool SetRemovableDeny(bool blocked)
        {
            string classPath = RemovablePath + "\\" + RemovableClassGuid;
            if (blocked)
            {
                bool changed = false;
                using (RegistryKey key = Registry.LocalMachine.CreateSubKey(classPath))
                {
                    if (key == null) throw new InvalidOperationException("Не удалось создать ключ политики RemovableStorageDevices.");
                    changed |= SetDword(key, "Deny_Read", 1);
                    changed |= SetDword(key, "Deny_Write", 1);
                    changed |= SetDword(key, "Deny_Execute", 1);
                }
                if (changed) Logger.Info("Политика запрета съёмных носителей включена.");
                return changed;
            }

            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(classPath))
                {
                    if (key == null) return false;
                }
                Registry.LocalMachine.DeleteSubKeyTree(classPath, false);
                Logger.Info("Политика запрета съёмных носителей снята.");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                return false;
            }
        }

        private static bool SetDword(RegistryKey key, string name, int value)
        {
            object current = key.GetValue(name);
            if (current is int && ((int)current) == value) return false;
            key.SetValue(name, value, RegistryValueKind.DWord);
            return true;
        }

        /// <summary>Полное снятие блокировки (используется при удалении).</summary>
        public static void RestoreAll()
        {
            try { SetUsbStorStart(StartEnabled); } catch (Exception ex) { Logger.Error(ex); }
            try { SetRemovableDeny(false); } catch (Exception ex) { Logger.Error(ex); }
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(RemovablePath))
                {
                    if (key != null && key.SubKeyCount == 0 && key.ValueCount == 0 && key.GetSubKeyNames().Length == 0)
                        Registry.LocalMachine.DeleteSubKey(RemovablePath, false);
                }
            }
            catch
            {
            }
            try { UsbDevices.Apply(false); } catch (Exception ex) { Logger.Error(ex); }
        }
    }
}
