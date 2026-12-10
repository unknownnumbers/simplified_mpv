local mp = require('mp')
local log = require('mp.msg')

local state_path = mp.command_native({'expand-path', '~~/volume-state.log'})
local volume_limit = mp.get_property_number('volume-max', 130)

local function read_volume()
    local file = io.open(state_path, 'rb')
    if not file then return nil end
    local size = file:seek('end') or 0
    file:seek('set', math.max(0, size - 4096))
    local tail = file:read('*a') or ''
    file:close()
    local latest
    for row in tail:gmatch('\n(%d+%.%d%d%d%d%d%d)\n') do
        local value = tonumber(row)
        if value and value <= 1000 then latest = value end
    end
    return latest and math.min(latest, volume_limit)
end

if not mp.get_property_bool('option-info/volume/set-from-commandline') then
    local remembered = read_volume()
    if remembered then mp.set_property_number('volume', remembered) end
end

local current = mp.get_property_number('volume')
local pending

local function save_volume()
    if pending == nil then return end
    -- Append one complete record so another open player or an interrupted write
    -- cannot invalidate the previously saved value.
    local file, err = io.open(state_path, 'ab')
    if not file then log.warn(err); return end
    local written, write_error = file:write(string.format('\n%.6f\n', pending))
    local closed, close_error = file:close()
    if written and closed then
        pending = nil
    else
        log.warn(write_error or close_error or 'Unable to save volume')
    end
end

local save_timer = mp.add_timeout(0.4, save_volume)
save_timer:kill()
mp.observe_property('volume', 'number', function(_, volume)
    if volume == nil or volume == current or mp.get_property_bool('option-info/volume/set-locally') then
        return
    end
    current, pending = volume, volume
    save_timer:kill()
    save_timer:resume()
end)
mp.register_event('shutdown', save_volume)

