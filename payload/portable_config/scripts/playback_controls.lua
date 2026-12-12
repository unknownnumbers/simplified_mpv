local mp = require('mp')
local utils = require('mp.utils')
local log = require('mp.msg')
local input = require('mp.input')
local options = require('mp.options')

local power_shell = (os.getenv('SystemRoot') or 'C:\\Windows')
    .. '\\System32\\WindowsPowerShell\\v1.0\\powershell.exe'
local dialog_open = false

local dialog_types = {
    media = {
        widget = 'OpenFileDialog',
        multi = true,
        filter = 'Media|*.mkv;*.mp4;*.m4v;*.webm;*.avi;*.mov;*.wmv;*.ts;*.m2ts;*.mpg;*.flac;*.mp3;*.m4a;*.aac;*.wav;*.ogg;*.opus;*.m3u;*.m3u8;*.pls;*.iso|All files|*.*',
    },
    folder = {widget = 'FolderBrowserDialog'},
    subtitle = {
        widget = 'OpenFileDialog',
        filter = 'Subtitles|*.srt;*.ass;*.ssa;*.vtt;*.sub;*.idx;*.sup;*.lrc;*.smi|All files|*.*',
    },
    audio = {
        widget = 'OpenFileDialog',
        filter = 'Audio|*.flac;*.mka;*.ac3;*.eac3;*.dts;*.aac;*.m4a;*.mp3;*.opus;*.ogg;*.wav|All files|*.*',
    },
}

local function choose(kind, on_accept)
    if dialog_open then return end
    local spec = dialog_types[kind]
    local command = [=[
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        Add-Type -AssemblyName System.Windows.Forms
        [Windows.Forms.Application]::EnableVisualStyles()
    ]=] .. ('\n$dialog = [Windows.Forms.%s]::new()\n'):format(spec.widget)
    if kind == 'folder' then
        command = command .. '$dialog.ShowNewFolderButton = $false\n'
    else
        command = command .. ('$dialog.Filter = \'%s\'\n'):format(spec.filter)
        command = command .. '$dialog.CheckFileExists = $true\n'
        if spec.multi then command = command .. '$dialog.Multiselect = $true\n' end
    end
    local paths = kind == 'folder' and '@($dialog.SelectedPath)' or '@($dialog.FileNames)'
    command = command .. ([=[
        try {
            if ($dialog.ShowDialog() -eq [Windows.Forms.DialogResult]::OK) {
                [Console]::WriteLine((ConvertTo-Json -InputObject %s -Compress))
            }
        } finally {
            $dialog.Dispose()
        }
    ]=]):format(paths)

    dialog_open = true
    mp.command_native_async({
        name = 'subprocess',
        args = {power_shell, '-NoLogo', '-NoProfile', '-STA', '-WindowStyle', 'Hidden', '-Command', command},
        playback_only = false,
        capture_stdout = true,
        capture_stderr = true,
    }, function(ok, result, error_text)
        dialog_open = false
        if not ok or not result or result.status ~= 0 then
            log.error('Windows dialog failed: ' .. tostring(error_text or result and result.stderr))
            mp.osd_message('無法開啟檔案選擇視窗')
            return
        end
        if result.stdout == '' then return end
        local selected = utils.parse_json(result.stdout)
        if type(selected) == 'table' and #selected > 0 then on_accept(selected) end
    end)
end

local function play_queued_item(index)
    local id = mp.get_property_number('playlist/' .. index .. '/id')
    if not id then return end
    mp.set_property_number('user-data/folder-playlist/explicit-entry', id)
    if not mp.commandv('playlist-play-index', index) then return end
    mp.set_property_bool('pause', false)
    return id
end

local function append_path_command(kind, path)
    local extension = path:lower():match('%.([^./\\]+)$')
    if kind == 'folder' or extension == 'pls' then return 'loadlist' end
    if extension ~= 'm3u' and extension ~= 'm3u8' then return 'loadfile' end

    -- HLS uses M3U syntax but is one playable stream.
    local file = io.open(path, 'rb')
    if not file then return 'loadfile' end
    local hls = false
    for line in file:lines() do
        if line:upper():match('^#EXT%-X%-') then hls = true; break end
    end
    file:close()
    return hls and 'loadfile' or 'loadlist'
end

local function open_media(kind, append)
    choose(kind, function(paths)
        if append then
            local command = {'script-message-to', 'playlist_panel', 'append-paths', 'play'}
            for _, path in ipairs(paths) do
                command[#command + 1] = append_path_command(kind, path)
                command[#command + 1] = path
            end
            mp.command_native(command)
            return
        end
        for index, path in ipairs(paths) do
            mp.commandv('loadfile', path, index == 1 and 'replace' or 'append')
        end
    end)
end

local function add_track(kind, command)
    choose(kind, function(paths)
        mp.commandv(command, paths[1], 'select')
    end)
end

local low_latency = {
    ['cache-pause'] = 'no',
    ['cache-pause-initial'] = 'no',
    ['cache-secs'] = '2',
    ['demuxer-readahead-secs'] = '0.25',
}

local network_schemes = {
    http = true, https = true, rtsp = true, rtsps = true, rtmp = true, rtmps = true,
    udp = true, srt = true,
}

local function paste_url(low_delay)
    mp.commandv('update-clipboard', 'text', '150')
    local url = mp.get_property('clipboard/text', ''):match('^%s*(.-)%s*$')
    local scheme = url:match('^([%a][%w+.-]*)://[^/?#]+')
    if not scheme or not network_schemes[scheme:lower()] or url:find('[%s%c]') then
        mp.osd_message('剪貼簿中需要一個完整的串流或影片網址')
        return
    end
    if low_delay then
        mp.command_native({'loadfile', url, 'replace', -1, low_latency})
    else
        mp.commandv('loadfile', url, 'replace')
    end
end

mp.register_script_message('open-files', function() open_media('media', false) end)
mp.register_script_message('append-files', function() open_media('media', true) end)
mp.register_script_message('open-folder', function() open_media('folder', false) end)
mp.register_script_message('append-folder', function() open_media('folder', true) end)
mp.register_script_message('load-subtitle', function() add_track('subtitle', 'sub-add') end)
mp.register_script_message('load-audio', function() add_track('audio', 'audio-add') end)
mp.register_script_message('open-url', function() paste_url(false) end)
mp.register_script_message('open-url-low-latency', function() paste_url(true) end)
mp.register_script_message('toggle-episode-autoload', function()
    mp.commandv('script-message-to', 'folder_playlist', 'toggle')
end)
mp.observe_property('user-data/folder-playlist/enabled', 'bool', function(_, enabled)
    mp.set_property_bool('user-data/playback-controls/episode-autoload', enabled == true)
end)

local stopped_entry_id
local selection_to_restore

local function playing_entry_id()
    local index = mp.get_property_number('playlist-playing-pos', -1)
    return index >= 0 and mp.get_property_number('playlist/' .. index .. '/id') or nil
end

mp.register_script_message('stop-playback', function()
    if mp.get_property_bool('idle-active') then return end
    stopped_entry_id = playing_entry_id()
    selection_to_restore = stopped_entry_id
    if not mp.commandv('stop', 'keep-playlist') then
        stopped_entry_id = nil
        selection_to_restore = nil
    end
end)

-- mpv clears the current marker when it finishes stopping. Restore the same item
-- in idle mode, where setting the marker leaves playback stopped.
local function restore_selection()
    if not selection_to_restore or not mp.get_property_bool('idle-active')
            or mp.get_property_number('playlist-current-pos', -1) >= 0 then return end
    local entry_id = selection_to_restore
    selection_to_restore = nil
    for index, entry in ipairs(mp.get_property_native('playlist', {})) do
        if entry.id == entry_id then
            mp.set_property_number('playlist-current-pos', index - 1)
            return
        end
    end
end
mp.observe_property('idle-active', 'bool', restore_selection)
mp.observe_property('playlist-current-pos', 'number', restore_selection)

mp.add_hook('on_preloaded', 50, function()
    if stopped_entry_id and playing_entry_id() == stopped_entry_id
            and mp.get_property_bool('seekable') and not mp.get_property_bool('partially-seekable') then
        mp.set_property('file-local-options/start', '0')
    end
    stopped_entry_id = nil
    selection_to_restore = nil
end)

mp.register_script_message('toggle-playback', function()
    if not mp.get_property_bool('idle-active') then
        mp.commandv('cycle', 'pause')
    elseif mp.get_property_number('playlist-count', 0) > 0 then
        local index = math.max(0, mp.get_property_number('playlist-current-pos', -1))
        play_queued_item(index)
    end
end)

math.randomseed(os.time() + utils.getpid())
mp.register_script_message('start-at-random-item', function()
    local count = mp.get_property_number('playlist-count', 0)
    if count < 1 then return end
    local id = play_queued_item(math.random(count) - 1)
    if id then mp.commandv('script-message', 'portable-playlist-panel-locate-random', tostring(id)) end
end)

local loop_labels = {off = '不循環', track = '單曲循環', playlist = '清單循環'}

local function set_loop_mode(mode)
    if not loop_labels[mode] then return end
    mp.set_property('ab-loop-a', 'no')
    mp.set_property('ab-loop-b', 'no')
    mp.set_property('loop-file', mode == 'track' and 'inf' or 'no')
    mp.set_property('loop-playlist', mode == 'playlist' and 'inf' or 'no')
    mp.osd_message(loop_labels[mode])
end

mp.register_script_message('set-loop-mode', set_loop_mode)
mp.register_script_message('cycle-loop-mode', function()
    if mp.get_property('loop-file', 'no') ~= 'no' then set_loop_mode('playlist')
    elseif mp.get_property('loop-playlist', 'no') ~= 'no' then set_loop_mode('off')
    else set_loop_mode('track') end
end)

local speed_memory_property = 'user-data/playback-controls/speed-memory'
local speed_state_path = mp.command_native({'expand-path', '~~/speed-state.log'})
local speed_min, speed_max = 0.01, 100

local function valid_speed(speed)
    return speed and speed >= speed_min and speed <= speed_max
end

local function read_speed_state()
    local file = io.open(speed_state_path, 'rb')
    if not file then return true, nil, 1 end
    local size = file:seek('end') or 0
    file:seek('set', math.max(0, size - 4096))
    local tail = file:read('*a') or ''
    file:close()
    local enabled, current, previous = true, nil, 1
    for remember, rate, preset in tail:gmatch('\n([01]) ([^%s]+) ([^%s]+)\n') do
        rate, preset = tonumber(rate), tonumber(preset)
        if valid_speed(rate) and valid_speed(preset) then
            enabled, current, previous = remember == '1', rate, preset
        end
    end
    return enabled, current, previous
end

local speed_memory, saved_speed, speed_preset = read_speed_state()
local speed_from_cli = mp.get_property_bool('option-info/speed/set-from-commandline')
if speed_memory and saved_speed and not speed_from_cli then
    mp.set_property_number('speed', saved_speed)
end
local current_speed = mp.get_property_number('speed', 1)
if not speed_memory then speed_preset = 1 end
if current_speed ~= 1 then speed_preset = current_speed end
mp.set_property_bool(speed_memory_property, speed_memory)

local function write_speed_state(enabled)
    local file, err = io.open(speed_state_path, 'ab')
    if file then
        local record = string.format('\n%d %.17g %.17g\n', enabled and 1 or 0,
            enabled and current_speed or 1, enabled and speed_preset or 1)
        local written, write_error = file:write(record)
        local closed, close_error = file:close()
        if written and closed then return true end
        err = write_error or close_error
    end
    log.warn('Could not save playback speed: ' .. tostring(err))
    return false
end

local speed_dirty = false
local function save_speed_if_dirty()
    if speed_dirty and write_speed_state(speed_memory) then speed_dirty = false end
end

local speed_save_timer = mp.add_timeout(0.4, save_speed_if_dirty)
speed_save_timer:kill()
local function remember_speed(speed)
    if not valid_speed(speed) or speed == current_speed or mp.get_property_bool('option-info/speed/set-locally') then
        return
    end
    current_speed = speed
    if speed ~= 1 then speed_preset = speed end
    if speed_memory then
        speed_dirty = true
        speed_save_timer:kill()
        speed_save_timer:resume()
    end
end

mp.observe_property('speed', 'number', function(_, speed) remember_speed(speed) end)
mp.register_event('shutdown', function()
    remember_speed(mp.get_property_number('speed'))
    save_speed_if_dirty()
end)

local first_load = true
mp.add_hook('on_load', 50, function()
    if not speed_memory and not (first_load and speed_from_cli) then
        remember_speed(mp.get_property_number('speed'))
        mp.set_property_number('speed', 1)
    end
    first_load = false
end)

local function apply_speed(speed)
    remember_speed(mp.get_property_number('speed'))
    if mp.set_property_number('speed', speed) then
        remember_speed(mp.get_property_number('speed'))
        mp.osd_message(string.format('倍速 %g×', speed))
    end
end

mp.register_script_message('toggle-speed', function()
    local speed = mp.get_property_number('speed', 1)
    apply_speed(speed == 1 and speed_preset or 1)
end)

mp.register_script_message('toggle-speed-memory', function()
    remember_speed(mp.get_property_number('speed'))
    local enabled = not speed_memory
    if not write_speed_state(enabled) then
        mp.osd_message('無法儲存倍速記憶設定')
        return
    end
    speed_memory, speed_dirty = enabled, false
    speed_save_timer:kill()
    mp.set_property_bool(speed_memory_property, enabled)
    mp.osd_message(enabled and '已開啟全域倍速記憶' or '已關閉全域倍速記憶')
end)

local shortcuts_visible = 'user-data/playback-controls/shortcuts-visible'
local step_definitions = {
    seek_short = {default = 0.5, label = '小幅跳轉', unit = '秒'},
    seek_long = {default = 5, label = '大幅跳轉', unit = '秒'},
    volume_small = {default = 0.5, label = '小幅音量調整', unit = '點'},
    volume_medium = {default = 2.5, label = '中幅音量調整', unit = '點'},
    volume_large = {default = 5, label = '大幅音量調整', unit = '點'},
    speed = {default = 0.1, label = '倍速步進', unit = '×'},
}
local steps = {}
for name, definition in pairs(step_definitions) do steps[name] = definition.default end

local function valid_step(value)
    return value and value > 0 and value < math.huge
end

options.read_options(steps, 'control_steps')
for name, definition in pairs(step_definitions) do
    if not valid_step(steps[name]) then steps[name] = definition.default end
end

mp.register_script_message('adjust-step', function(name, direction)
    local step = steps[name]
    local sign = tonumber(direction)
    if not step or (sign ~= 1 and sign ~= -1) then return end
    if name:sub(1, 5) == 'seek_' then
        if mp.commandv('seek', step * sign, 'relative+exact') then
            mp.commandv('script-binding', 'uosc/flash-timeline')
            mp.osd_message(string.format('%s %g 秒', sign > 0 and '前進' or '後退', step))
        end
    elseif name == 'speed' then
        local target = mp.get_property_number('speed', 1) + step * sign
        target = tonumber(string.format('%.12g', math.max(speed_min, math.min(speed_max, target))))
        apply_speed(target)
    else
        if mp.commandv('osd-bar', 'add', 'volume', step * sign) then
            local volume = mp.get_property_number('volume', 0)
            local mute_label = mp.get_property_bool('mute') and ' (靜音)' or ''
            mp.osd_message(string.format('音量 %g%%%s', volume, mute_label))
        end
    end
end)

local shortcuts_overlay = mp.create_osd_overlay('ass-events')
shortcuts_overlay.res_y = 720

local function draw_shortcuts()
    shortcuts_overlay.data = '{\\an7\\pos(24,24)\\fs24\\bord3\\shad0}' .. table.concat({
        '常用快捷鍵 (F1 收起)',
        '← / →  後退 / 前進 ' .. steps.seek_short .. ' 秒',
        'Ctrl+← / →  後退 / 前進 ' .. steps.seek_long .. ' 秒',
        'Shift+← / →  上一項 / 下一項',
        '↑ / ↓  音量 ±' .. steps.volume_small .. ' 點',
        'Ctrl+↑ / ↓  音量 ±' .. steps.volume_medium .. ' 點',
        'Shift+↑ / ↓  音量 ±' .. steps.volume_large .. ' 點',
        'Space  播放 / 暫停    E  停止    M  靜音',
        'A / D  減慢 / 加快 ' .. steps.speed .. '×    S  切換原速與上次倍速',
        'L  切換循環模式    R  隨機播放    Q  隨機開始',
        'F  全螢幕    Esc  離開全螢幕    T  視窗置頂',
        'H  開關播放清單    I  開關播放資訊',
        'Ctrl+O  開檔    Ctrl+V  開網址',
        'Ctrl+Z / Ctrl+Y  復原 / 重做清單操作',
    }, '\\N')
    shortcuts_overlay:update()
end

local function hide_shortcuts()
    shortcuts_overlay:remove()
    mp.set_property_bool(shortcuts_visible, false)
end

local shortcuts_timer = mp.add_timeout(10, hide_shortcuts)
shortcuts_timer:kill()
mp.set_property_bool(shortcuts_visible, false)
mp.register_script_message('toggle-shortcuts', function()
    if shortcuts_timer:is_enabled() then
        shortcuts_timer:kill()
        hide_shortcuts()
    else
        draw_shortcuts()
        mp.set_property_bool(shortcuts_visible, true)
        shortcuts_timer:resume()
    end
end)

mp.register_script_message('edit-step', function(name)
    local definition = step_definitions[name]
    if not definition then return end
    input.get({
        prompt = string.format('%s (目前 %s %s)', definition.label, steps[name], definition.unit),
        submit = function(text)
            local step = tonumber(text)
            if not valid_step(step) then
                mp.osd_message('請輸入大於 0 的數字')
                return
            end
            if step == steps[name] then return end

            local path = mp.command_native({'expand-path', '~~/script-opts/control_steps.conf'})
            local file, err = io.open(path, 'ab')
            local saved = false
            if file then
                local written, write_error = file:write('\n' .. name .. '=' .. string.format('%.17g', step) .. '\n')
                local closed, close_error = file:close()
                saved, err = written and closed, write_error or close_error
            end
            if not saved then
                log.warn('Could not save control step: ' .. tostring(err))
                mp.osd_message('無法儲存步進設定')
                return
            end

            steps[name] = step
            if shortcuts_timer:is_enabled() then draw_shortcuts() end
            mp.osd_message(string.format('%s已設為 %s %s', definition.label, step, definition.unit))
        end,
    })
end)
