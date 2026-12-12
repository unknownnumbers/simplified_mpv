local mp = require('mp')
local utils = require('mp.utils')
local log = require('mp.msg')

local ipc_option = 'options/input-ipc-server'
local pipe_prefix = '\\\\.\\pipe\\'
local panel_running = false
local close_requested = false
local reopen_after_close = false
local panel_requested = false
local loaded_entry_id
local last_duration
local last_title

local function report_title(force)
    if not panel_requested or not loaded_entry_id then return end
    local index = mp.get_property_number('playlist-playing-pos', -1)
    if index < 0 or mp.get_property('playlist/' .. index .. '/id') ~= loaded_entry_id then return end
    local metadata = mp.get_property_native('metadata') or {}
    local title, stream_title
    for key, value in pairs(metadata) do
        if type(value) == 'string' and value:find('%S') then
            if key:lower() == 'title' then title = value break end
            if key:lower() == 'icy-title' then stream_title = value end
        end
    end
    title = title or stream_title or ''
    if force or title ~= last_title then
        last_title = title
        mp.commandv('script-message', 'portable-playlist-panel-title', loaded_entry_id, title)
    end
end

local function report_duration(force)
    if not panel_requested or not loaded_entry_id then return end

    local index = mp.get_property_number('playlist-playing-pos', -1)
    if index < 0 or mp.get_property('playlist/' .. index .. '/id') ~= loaded_entry_id then return end

    local duration = mp.get_property_number('duration')
    if not duration or duration <= 0 or duration == math.huge then return end
    local seconds = math.floor(duration)
    if force or seconds ~= last_duration then
        last_duration = seconds
        mp.commandv('script-message', 'portable-playlist-panel-duration', loaded_entry_id, seconds)
    end
end

local function open_panel()
    local executable = mp.find_config_file('helpers/PlaylistPanel.exe')
    if not executable then
        mp.osd_message('找不到播放清單視窗程式')
        return
    end

    local server = mp.get_property(ipc_option, '')
    local owns_server = server == ''
    if owns_server then
        server = string.format('mpv-playlist-%d-%d', utils.getpid(), math.floor(mp.get_time() * 1000))
        local ok, err = mp.set_property(ipc_option, server)
        if not ok then
            log.error('Could not open the local playlist connection: ' .. tostring(err))
            mp.osd_message('無法開啟播放清單連線')
            return
        end
    end

    local pipe = server
    if server:sub(1, #pipe_prefix):lower() == pipe_prefix then
        pipe = server:sub(#pipe_prefix + 1)
    end

    panel_running = true
    mp.command_native_async({
        name = 'subprocess',
        args = {executable, pipe, tostring(utils.getpid())},
        playback_only = false,
    }, function(ok, result, err)
        local status = result and result.status
        local reopen = reopen_after_close
        -- Exit 0 means the panel closed locally. A toggle received after
        -- that click, while the process was still exiting, means reopen.
        if close_requested and status == 0 then reopen = not reopen end
        panel_running = false
        close_requested = false
        reopen_after_close = false
        panel_requested = false
        if owns_server and mp.get_property(ipc_option) == server then
            mp.set_property(ipc_option, '')
        end
        if not ok or (status ~= 0 and status ~= 10) then
            log.error('Playlist window failed: ' .. tostring(err or (result and result.status)))
            mp.osd_message('播放清單視窗無法開啟或已中斷')
        elseif reopen then
            open_panel()
        end
    end)
end

mp.register_script_message('open', function()
    if not panel_running then
        open_panel()
    elseif close_requested then
        reopen_after_close = not reopen_after_close
    else
        close_requested = true
        mp.commandv('script-message', 'portable-playlist-panel-close')
    end
end)

mp.register_script_message('state', function()
    -- A second click can arrive before the newly launched helper connects.
    if close_requested then
        mp.commandv('script-message', 'portable-playlist-panel-close')
        return
    end
    panel_requested = true
    mp.commandv('script-message', 'portable-playlist-panel-directory', mp.get_property('working-directory', ''))
    report_duration(true)
    report_title(true)
end)

mp.register_event('start-file', function()
    loaded_entry_id = nil
    last_duration = nil
    last_title = nil
end)
mp.register_event('file-loaded', function()
    local index = mp.get_property_number('playlist-playing-pos', -1)
    if index < 0 then return end
    loaded_entry_id = mp.get_property('playlist/' .. index .. '/id')
    report_duration(false)
    report_title(false)
end)
mp.observe_property('duration', 'number', function() report_duration(false) end)
mp.observe_property('metadata', 'native', function() report_title(false) end)

local function act_on_item(action, id)
    local entry_id = tonumber(id)
    if not entry_id then return end
    local entries = mp.get_property_native('playlist', {})
    for i, entry in ipairs(entries) do
        if entry.id == entry_id then
            local index = i - 1
            -- mpv moves an entry before the target index, or to the end.
            if action == 'play' then
                mp.set_property_number('user-data/folder-playlist/explicit-entry', entry_id)
                mp.commandv('playlist-play-index', index)
                mp.set_property_bool('pause', false)
            elseif action == 'remove' then
                mp.commandv('playlist-remove', index)
            elseif action == 'up' and i > 1 then
                mp.commandv('playlist-move', index, index - 1)
            elseif action == 'down' and i < #entries then
                mp.commandv('playlist-move', index, index + 2)
            end
            return
        end
    end
end
mp.register_script_message('item', act_on_item)

mp.register_script_message('media-info', function()
    local path = mp.get_property('path', '')
    if path == '' or path == '-' or (path:match('^[%a][%w+.-]*://') and not path:lower():match('^file://')) then
        mp.osd_message('請選擇本機媒體檔案')
        return
    end
    if not path:lower():match('^file://') then
        path = utils.join_path(mp.get_property('working-directory', '.'), path)
    end
    local helper = mp.find_config_file('helpers/PlaylistPanel.exe')
    if not helper then mp.osd_message('找不到媒體資訊視窗程式'); return end
    mp.command_native_async({
        name = 'subprocess', args = {helper, '--media-info', path}, playback_only = false,
    }, function(ok, result)
        if not ok or not result or result.status ~= 0 then mp.osd_message('無法開啟媒體資訊') end
    end)
end)

-- Keep the same mpv entries, including duplicate paths and the playing entry.
local function queue_snapshot()
    local order, position = {}, {}
    for i, entry in ipairs(mp.get_property_native('playlist', {})) do
        order[i], position[entry.id] = entry.id, i
    end
    return order, position
end

local function move_before(order, position, id, anchor)
    local from = position[id]
    local to = anchor and position[anchor] or (#order + 1)
    if from == to or from + 1 == to then return true end
    -- A second IPC client may have changed either index since this snapshot.
    if mp.get_property_number('playlist/' .. (from - 1) .. '/id') ~= id
        or (anchor and mp.get_property_number('playlist/' .. (to - 1) .. '/id') ~= anchor)
        or (not anchor and mp.get_property_number('playlist-count') ~= #order) then return false end
    if not mp.commandv('playlist-move', from - 1, to - 1) then return false end
    table.remove(order, from)
    if from < to then to = to - 1 end
    table.insert(order, to, id)
    for i = math.min(from, to), math.max(from, to) do position[order[i]] = i end
    return true
end

mp.register_script_message('move-items', function(ids, target, side)
    if side ~= 'before' and side ~= 'after' then return end
    local order, position = queue_snapshot()
    local selected, moving = {}, {}
    for id in (ids or ''):gmatch('%d+') do selected[tonumber(id)] = true end
    local anchor = tonumber(target)
    if target and target ~= '' and (not position[anchor] or selected[anchor]) then return end
    for _, id in ipairs(order) do
        if selected[id] then moving[#moving + 1] = id end
    end
    if side == 'after' and anchor then
        local start = position[anchor] + 1
        anchor = nil
        for i = start, #order do
            if not selected[order[i]] then anchor = order[i]; break end
        end
    end
    local first = (anchor and position[anchor] or (#order + 1)) - #moving
    local already_there = true
    for i, id in ipairs(moving) do
        if order[first + i - 1] ~= id then already_there = false; break end
    end
    if already_there then return end
    for _, id in ipairs(moving) do
        if not move_before(order, position, id, anchor) then return end
    end
end)

mp.register_script_message('order-items', function(ids)
    local order, position = queue_snapshot()
    local requested, seen, desired = {}, {}, {}
    for value in (ids or ''):gmatch('%d+') do
        local id = tonumber(value)
        if position[id] and not seen[id] then
            requested[#requested + 1], seen[id] = id, true
        end
    end
    -- Entries added after the panel's snapshot keep their positions.
    local k = 1
    for i, id in ipairs(order) do
        if seen[id] then desired[i] = requested[k]; k = k + 1 else desired[i] = id end
    end
    for i, id in ipairs(desired) do
        if order[i] ~= id and not move_before(order, position, id, order[i]) then return end
    end
end)

mp.register_script_message('remove-items', function(ids)
    local selected = {}
    for id in (ids or ''):gmatch('%d+') do selected[tonumber(id)] = true end
    local entries = mp.get_property_native('playlist', {})
    local playing_id
    -- Remove later rows first so indices stay valid. Removing the playing
    -- row last lets mpv advance directly to a surviving row.
    for i = #entries, 1, -1 do
        local entry = entries[i]
        if selected[entry.id] then
            if entry.playing then
                playing_id = entry.id
            elseif mp.get_property_number('playlist/' .. (i - 1) .. '/id') == entry.id then
                mp.commandv('playlist-remove', i - 1)
            else
                act_on_item('remove', entry.id)
            end
        end
    end
    if playing_id then act_on_item('remove', playing_id) end
end)

mp.register_script_message('play-path', function(path, kind)
    if not path or path == '' then return end
    if kind == 'media' and mp.get_property_bool('user-data/folder-playlist/enabled') then
        if mp.commandv('loadfile', path, 'replace') then mp.set_property_bool('pause', false) end
        return
    end
    local added = mp.command_native({'loadfile', path, 'append'})
    if added and added.playlist_entry_id then act_on_item('play', added.playlist_entry_id) end
end)
