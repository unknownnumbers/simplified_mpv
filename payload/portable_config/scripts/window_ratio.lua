local mp = require('mp')
local log = require('mp.msg')

local checked = 'user-data/window-ratio/locked'
local native, lock
mp.set_property_bool(checked, false)

local function load_native()
    if native then return true end
    local file = mp.find_config_file('helpers/WindowRatio.dll')
    local err
    if file then native, err = package.loadlib(file, 'set_ratio') end
    if not native then log.error(err or 'WindowRatio.dll not found') end
    return native ~= nil
end

local function unlock()
    if not lock then return end
    native(lock.window, 0, 0)
    mp.set_property_bool('auto-window-resize', lock.auto_resize)
    lock = nil
    mp.set_property_bool(checked, false)
end

local function toggle()
    if lock then
        unlock()
        mp.osd_message('已解除視窗比例鎖定', 1.2)
        return
    end

    local window = mp.get_property_number('window-id')
    if not window or window == 0 or mp.get_property_bool('fullscreen') or
            mp.get_property_bool('window-maximized') or mp.get_property_bool('window-minimized') then
        mp.osd_message('請先還原視窗, 再鎖定比例', 1.8)
        return
    end
    local w, h
    if load_native() then w, h = native(window, -1, -1) end
    if not w then
        mp.osd_message('無法鎖定視窗比例', 1.8)
        return
    end
    lock = {window = window, w = w, h = h,
            auto_resize = mp.get_property_bool('auto-window-resize', true)}
    mp.set_property_bool('auto-window-resize', false)
    mp.set_property_bool(checked, true)
    mp.osd_message('已鎖定目前視窗比例', 1.2)
end

-- A new video output may replace the window during playback.
local function reconnect()
    if not lock then return end
    local window = mp.get_property_number('window-id')
    if not window or window == 0 or window == lock.window then return end
    if native(window, lock.w, lock.h) then
        native(lock.window, 0, 0)
        lock.window = window
    else
        unlock()
        mp.osd_message('視窗已變更, 比例鎖定已解除', 1.8)
    end
end

mp.register_script_message('toggle', toggle)
mp.register_event('video-reconfig', reconnect)
mp.register_event('shutdown', unlock)
