local mp = require('mp')
local utils = require('mp.utils')
local log = require('mp.msg')
local options = require('mp.options')

local property = 'user-data/folder-playlist/'
local settings = {enabled = false, sort = 'filename-asc'}
local function valid_sort(sort)
    if type(sort) ~= 'string' then return false end
    local field, direction = sort:match('^(%a+)%-(%a+)$')
    return (field == 'filename' or field == 'title' or field == 'duration' or field == 'extension')
        and (direction == 'asc' or direction == 'desc')
end

options.read_options(settings, 'folder_playlist')
if not valid_sort(settings.sort) then settings.sort = 'filename-asc' end
mp.set_property_native(property .. 'enabled', settings.enabled)
mp.set_property_native(property .. 'sort', settings.sort)

local function save(key, value, text)
    if settings[key] == value then return true end
    local path = mp.command_native({'expand-path', '~~/script-opts/folder_playlist.conf'})
    local file, err = io.open(path, 'ab')
    if file then
        local written, write_error = file:write('\n' .. key .. '=' .. text .. '\n')
        local closed, close_error = file:close()
        if written and closed then
            settings[key] = value
            mp.set_property_native(property .. key, value)
            return true
        end
        err = write_error or close_error
    end
    log.warn('Could not save folder playlist settings: ' .. tostring(err))
    mp.osd_message('無法儲存資料夾清單設定')
    return false
end

mp.register_script_message('toggle', function()
    local enabled = not settings.enabled
    if save('enabled', enabled, enabled and 'yes' or 'no') then
        mp.osd_message(enabled and '單檔開啟時會載入同資料夾媒體' or '已關閉單檔開啟時的資料夾載入')
    end
end)

mp.register_script_message('set-sort', function(sort)
    if valid_sort(sort) and save('sort', sort, sort) then
        mp.osd_message('已設定資料夾清單排序')
    end
end)

local last_entry_id
local queued_ids = {}
mp.observe_property('playlist-count', 'number', function(_, count)
    local seen = {}
    for _, entry in ipairs(mp.get_property_native('playlist', {})) do
        if (count or 0) > 1 or queued_ids[entry.id] then seen[entry.id] = true end
    end
    queued_ids = seen
end)

local function still_opening(id, count)
    if not settings.enabled or mp.get_property_number('playlist-count') ~= count then return false end
    local current = mp.get_property_number('playlist-current-pos', -1)
    return current >= 0 and mp.get_property_number('playlist/' .. current .. '/id') == id
end

mp.add_hook('on_preloaded', 50, function(hook)
    local playing = mp.get_property_number('playlist-playing-pos', -1)
    local id = playing >= 0 and mp.get_property_number('playlist/' .. playing .. '/id')
    local already_loaded = id == last_entry_id
    last_entry_id = id
    if not id or already_loaded or queued_ids[id] or not still_opening(id, 1) or mp.get_property('playlist-path')
            or mp.get_property_number(property .. 'explicit-entry') == id then return end

    local path = mp.get_property('playlist/' .. playing .. '/filename', '')
    local is_file_url = path:lower():match('^file://')
    if path == '' or path == '-' or (not is_file_url and path:find('://', 1, true)) then return end
    if not is_file_url then path = utils.join_path(mp.get_property('working-directory', '.'), path) end
    local helper = mp.find_config_file('helpers/PlaylistPanel.exe')
    if not helper then log.warn('Folder playlist needs PlaylistPanel.exe'); return end

    local sort = settings.sort
    hook:defer()
    local timer
    local request = mp.command_native_async({
        name = 'subprocess', args = {helper, '--folder-entries', path, sort},
        playback_only = false, capture_stdout = true, capture_stderr = true,
    }, function(ok, result, err)
        if not timer then return end
        timer:kill()
        timer = nil
        if ok and result and result.status == 0 then
            local folder = result.stdout ~= '' and utils.parse_json(result.stdout or '')
            if type(folder) == 'table' and type(folder.paths) == 'table' and type(folder.index) == 'number'
                    and folder.index >= 0 and folder.index < #folder.paths and settings.sort == sort then
                local count = 1
                for index, sibling in ipairs(folder.paths) do
                    if index ~= folder.index + 1 then
                        if not still_opening(id, count) or not mp.command_native({'loadfile', sibling, 'insert-at', index - 1}) then break end
                        count = count + 1
                    end
                end
            end
        else
            log.warn('Could not read folder playlist: ' .. tostring(err or result and result.status))
        end
        hook:cont()
    end)
    if not request then hook:cont(); return end
    timer = mp.add_timeout(10, function()
        timer = nil
        mp.abort_async_command(request)
        log.warn('Folder playlist scan took too long')
        mp.osd_message('讀取資料夾逾時, 繼續播放選定檔案')
        hook:cont()
    end)
end)
