local mp = require('mp')
local utils = require('mp.utils')
local log = require('mp.msg')

local ipc_option = 'options/input-ipc-server'
local pipe_prefix = '\\\\.\\pipe\\'
local helper_clients = {}
local owned_server
local panel_running = false
local toggle_requested = false
local queued_toggle = false
local panel_requested = false
local panel_can_summon = false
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

local function acquire_helper_pipe(client)
    local server = mp.get_property(ipc_option, '')
    if server == '' then
        server = string.format('mpv-playlist-%d-%d', utils.getpid(), math.floor(mp.get_time() * 1000))
        local ok, err = mp.set_property(ipc_option, server)
        if not ok then
            log.error('Could not open the local player connection: ' .. tostring(err))
            return
        end
        owned_server = server
    end
    helper_clients[client] = true
    if server:sub(1, #pipe_prefix):lower() == pipe_prefix then
        return server:sub(#pipe_prefix + 1)
    end
    return server
end

local function release_helper_pipe(client)
    helper_clients[client] = nil
    if not next(helper_clients) and owned_server then
        if mp.get_property(ipc_option) == owned_server then mp.set_property(ipc_option, '') end
        owned_server = nil
    end
end

mp.register_script_message('acquire-info-pipe', function()
    mp.commandv('script-message-to', 'playback_info', 'helper-pipe', acquire_helper_pipe('info') or '')
end)
mp.register_script_message('release-info-pipe', function() release_helper_pipe('info') end)

local function open_panel()
    local executable = mp.find_config_file('helpers/PlaylistPanel.exe')
    if not executable then
        mp.osd_message('找不到播放清單視窗程式')
        return
    end
    local pipe = acquire_helper_pipe('playlist')
    if not pipe then
        mp.osd_message('無法開啟播放清單連線')
        return
    end
    panel_running = true
    mp.command_native_async({
        name = 'subprocess',
        args = {executable, pipe, tostring(utils.getpid()), mp.get_property_bool('fullscreen') and 'fullscreen' or 'windowed'},
        playback_only = false,
    }, function(ok, result, err)
        local status = result and result.status
        local reopen = queued_toggle
        -- Exit 0 means the panel closed locally. A toggle received after
        -- that click, while the process was still exiting, means reopen.
        if toggle_requested and status == 0 then reopen = not reopen end
        panel_running = false
        toggle_requested = false
        queued_toggle = false
        panel_requested = false
        panel_can_summon = false
        release_helper_pipe('playlist')
        if not ok or (status ~= 0 and status ~= 10) then
            log.error('Playlist window failed: ' .. tostring(err or (result and result.status)))
            mp.osd_message('播放清單視窗無法開啟或已中斷')
        elseif reopen then
            open_panel()
        end
    end)
end

local function request_toggle()
    toggle_requested = true
    if panel_requested and panel_can_summon then
        mp.commandv('script-message', 'portable-playlist-panel-toggle',
            mp.get_property_bool('fullscreen') and 'fullscreen' or 'windowed')
    elseif panel_requested then
        mp.commandv('script-message', 'portable-playlist-panel-close')
    end
end

mp.register_script_message('open', function()
    if not panel_running then
        open_panel()
    elseif toggle_requested then
        queued_toggle = not queued_toggle
    else
        request_toggle()
    end
end)

mp.register_script_message('summoned', function()
    if not toggle_requested then return end
    toggle_requested = false
    if queued_toggle then
        queued_toggle = false
        request_toggle()
    end
end)

mp.register_script_message('state', function(capability)
    panel_requested = true
    panel_can_summon = capability == 'fullscreen-toggle'
    mp.commandv('script-message', 'portable-playlist-panel-directory', mp.get_property('working-directory', ''))
    report_duration(true)
    report_title(true)
    -- A second click can arrive before the newly launched helper connects.
    if toggle_requested then request_toggle() end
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

local function playlist_entries()
    return mp.get_property_native('playlist', {})
end

local undo_history = {}
local redo_history = {}
local undo_limit = 100
local undo_property = 'user-data/playlist-panel/can-undo'
local redo_property = 'user-data/playlist-panel/can-redo'

local function matches_queue(first, second)
    if #first ~= #second then return false end
    for i, entry in ipairs(first) do
        if entry.id ~= second[i].id then return false end
    end
    return true
end

local function report_history_state()
    mp.set_property_bool(undo_property, #undo_history > 0)
    mp.set_property_bool(redo_property, #redo_history > 0)
end

local function check_queue_history(entries)
    local undo, redo = undo_history[#undo_history], redo_history[#redo_history]
    if (undo and not matches_queue(undo.after, entries)) or (redo and not matches_queue(redo.before, entries)) then
        undo_history, redo_history = {}, {}
        return false
    end
    return true
end

local function remember_edit(before, sort_token)
    check_queue_history(before)
    local after = playlist_entries()
    if not matches_queue(before, after) then
        redo_history = {}
        local last = undo_history[#undo_history]
        if sort_token and last and sort_token == last.sort_token then
            before = table.remove(undo_history).before
        end
        if not matches_queue(before, after) then
            undo_history[#undo_history + 1] = {before = before, after = after, sort_token = sort_token}
            if #undo_history > undo_limit then table.remove(undo_history, 1) end
        end
    end
    report_history_state()
end

local function register_edit(name, handler)
    mp.register_script_message(name, function(...)
        local before = playlist_entries()
        handler(before, ...)
        remember_edit(before)
    end)
end

report_history_state()
mp.observe_property('playlist', 'native', function()
    if (#undo_history > 0 or #redo_history > 0) and not check_queue_history(playlist_entries()) then
        report_history_state()
    end
end)

local function act_on_item(entries, action, id)
    local entry_id = tonumber(id)
    if not entry_id then return end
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
register_edit('item', act_on_item)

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
local function queue_snapshot(entries)
    local order, position = {}, {}
    for i, entry in ipairs(entries) do
        order[i], position[entry.id] = entry.id, i
    end
    return order, position
end

local function move_before(order, position, id, anchor)
    local from = position[id]
    local to = anchor and position[anchor] or (#order + 1)
    if not from or (anchor and not position[anchor]) then return false end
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

register_edit('move-items', function(entries, ids, target, side)
    if side ~= 'before' and side ~= 'after' then return end
    local order, position = queue_snapshot(entries)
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

local function apply_order(order, position, desired)
    for i, id in ipairs(desired) do
        if order[i] ~= id and not move_before(order, position, id, order[i]) then return false end
    end
    return true
end

mp.register_script_message('order-items', function(ids, sort_token, expected)
    local entries = playlist_entries()
    local order, position = queue_snapshot(entries)
    if expected and expected ~= '' and table.concat(order, ',') ~= expected then return end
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
    apply_order(order, position, desired)
    remember_edit(entries, sort_token)
end)

register_edit('remove-items', function(entries, ids)
    local selected = {}
    for id in (ids or ''):gmatch('%d+') do selected[tonumber(id)] = true end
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
                act_on_item(playlist_entries(), 'remove', entry.id)
            end
        end
    end
    if playing_id then act_on_item(playlist_entries(), 'remove', playing_id) end
end)

register_edit('shuffle-queue', function() mp.commandv('playlist-shuffle') end)
register_edit('unshuffle-queue', function() mp.commandv('playlist-unshuffle') end)

register_edit('append-paths', function(entries, mode, ...)
    local args = {...}
    for i = 1, #args - 1, 2 do
        local command, path = args[i], args[i + 1]
        if (command == 'loadfile' or command == 'loadlist') and path ~= '' then
            mp.commandv(command, path, 'append')
        end
    end
    local first_added = mp.get_property_number('playlist/' .. #entries .. '/id')
    if first_added and mode == 'play' and mp.get_property_bool('idle-active') then
        act_on_item(playlist_entries(), 'play', first_added)
    end
end)

local function active_queue_id()
    if mp.get_property_bool('idle-active') then return nil end
    local position = mp.get_property_number('playlist-current-pos', -1)
    return position >= 0 and mp.get_property_number('playlist/' .. position .. '/id') or nil
end

register_edit('remove-duplicates', function(entries, ...)
    local groups, keep = {}, {}
    for group, ids in ipairs({...}) do
        for value in ids:gmatch('%d+') do groups[tonumber(value)] = group end
    end
    for _, entry in ipairs(entries) do
        local group = groups[entry.id]
        local prior = group and keep[group]
        if group and (not prior or entry.playing or (entry.current and not prior.playing)) then
            keep[group] = entry
        end
    end

    local removed = 0
    for i = #entries, 1, -1 do
        local entry = entries[i]
        local group = groups[entry.id]
        -- Recheck the active ID because playback can advance after the menu opened.
        if group and keep[group] ~= entry and entry.id ~= active_queue_id()
                and mp.get_property_number('playlist/' .. (i - 1) .. '/id') == entry.id
                and mp.commandv('playlist-remove', i - 1) then
            removed = removed + 1
        end
    end
    if removed > 0 then mp.osd_message(string.format('已移除 %d 個重複項目', removed)) end
end)

local function update_history_ids(history, new_ids, retained)
    for _, edit in ipairs(history) do
        for _, snapshot in ipairs({edit.before, edit.after}) do
            local present = {}
            for _, row in ipairs(snapshot) do
                row.id = new_ids[row.id] or row.id
                present[row.id] = true
            end
            for _, row in ipairs(retained) do
                if not present[row.id] then snapshot[#snapshot + 1] = row end
            end
        end
    end
end

local function restore_queue_edit(redo)
    local entries = playlist_entries()
    check_queue_history(entries)
    local source, destination, side, action
    if redo then
        source, destination, side, action = redo_history, undo_history, 'after', '重做'
    else
        source, destination, side, action = undo_history, redo_history, 'before', '復原'
    end
    local edit = source[#source]
    if not edit then
        report_history_state()
        mp.osd_message('沒有可' .. action .. '的清單操作')
        return
    end

    local _, position = queue_snapshot(entries)
    local desired, keep, restored, new_ids = {}, {}, {}, {}
    for i, entry in ipairs(edit[side]) do
        local id = entry.id
        if not position[id] then
            local added = mp.command_native({'loadfile', entry.filename, 'append'})
            id = added and added.playlist_entry_id
            if not id then
                for _, restored_id in ipairs(restored) do act_on_item(playlist_entries(), 'remove', restored_id) end
                mp.osd_message('無法' .. action .. '清單')
                return
            end
            restored[#restored + 1] = id
            new_ids[entry.id] = id
            if entry.title and entry.title ~= '' then
                local index = mp.get_property_number('playlist-count', 0) - 1
                if mp.get_property_number('playlist/' .. index .. '/id') == id then
                    mp.set_property('playlist/' .. index .. '/title', entry.title)
                end
            end
        end
        desired[i], keep[id] = id, true
    end

    -- Preserve playback when the target snapshot omits the active entry.
    local retained = {}
    for i = #entries, 1, -1 do
        local id = entries[i].id
        if not keep[id] then
            if id == active_queue_id() then
                retained[#retained + 1] = entries[i]
            else
                act_on_item(playlist_entries(), 'remove', id)
            end
        end
    end
    for _, entry in ipairs(retained) do desired[#desired + 1] = entry.id end
    local order, current_positions = queue_snapshot(playlist_entries())
    local reordered = apply_order(order, current_positions, desired)
    local result = playlist_entries()
    local result_order = queue_snapshot(result)
    if reordered and table.concat(result_order, ',') == table.concat(desired, ',') then
        if next(new_ids) or #retained > 0 then
            -- Reloaded rows have new IDs. The active entry is kept in snapshots on this side of the edit.
            update_history_ids(source, new_ids, retained)
            update_history_ids(destination, new_ids, {})
        end
        table.remove(source)
        edit[side] = result
        edit.sort_token = nil
        destination[#destination + 1] = edit
        mp.osd_message('已' .. action .. '清單操作' .. (#retained > 0 and ', 保留正在播放的項目' or ''))
    else
        undo_history, redo_history = {}, {}
        mp.osd_message('清單已變動, 無法' .. action)
    end
    report_history_state()
end

mp.register_script_message('undo-queue-edit', function() restore_queue_edit(false) end)
mp.register_script_message('redo-queue-edit', function() restore_queue_edit(true) end)

mp.register_script_message('play-path', function(path, kind)
    if not path or path == '' then return end
    if kind == 'media' and mp.get_property_bool('user-data/folder-playlist/enabled') then
        if mp.commandv('loadfile', path, 'replace') then mp.set_property_bool('pause', false) end
        return
    end
    local before = playlist_entries()
    local added = mp.command_native({'loadfile', path, 'append'})
    if added and added.playlist_entry_id then
        remember_edit(before)
        act_on_item(playlist_entries(), 'play', added.playlist_entry_id)
    end
end)
