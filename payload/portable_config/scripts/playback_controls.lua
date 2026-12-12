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
    if mp.commandv('playlist-play-index', index) then mp.set_property_bool('pause', false) end
end

local function open_media(kind, append)
    choose(kind, function(paths)
        if append and kind == 'media' and #paths == 1 and mp.get_property_number('playlist-count', 0) == 0
                and mp.get_property_bool('user-data/folder-playlist/enabled') then
            local added = mp.command_native({'loadfile', paths[1], 'append'})
            if added and mp.get_property_number('playlist/0/id') == added.playlist_entry_id then play_queued_item(0) end
            return
        end
        for index, path in ipairs(paths) do
            local flags = 'append'
            if index == 1 then flags = append and 'append+play' or 'replace' end
            mp.commandv('loadfile', path, flags)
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
    if count > 0 then play_queued_item(math.random(count) - 1) end
end)

mp.register_script_message('toggle-file-loop', function()
    local enable = mp.get_property('loop-file') ~= 'inf'
    if enable then
        mp.set_property('ab-loop-a', 'no')
        mp.set_property('ab-loop-b', 'no')
    end
    mp.set_property('loop-file', enable and 'inf' or 'no')
    mp.osd_message(enable and '單檔循環已開啟' or '單檔循環已關閉')
end)

local shortcuts_visible = 'user-data/playback-controls/shortcuts-visible'
local step_definitions = {
    seek_short = {default = 0.5, label = '小幅跳轉', unit = '秒'},
    seek_long = {default = 5, label = '大幅跳轉', unit = '秒'},
    volume_small = {default = 0.5, label = '小幅音量調整', unit = '點'},
    volume_medium = {default = 2.5, label = '中幅音量調整', unit = '點'},
    volume_large = {default = 5, label = '大幅音量調整', unit = '點'},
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
        '空格  播放 / 暫停',
        'f  全螢幕    Esc  離開全螢幕',
        'L  單檔循環    m  靜音    Backspace  回到 1×',
        'Ctrl+O  開檔    Ctrl+Shift+O  加入佇列',
        'Ctrl+V  開網址    F8  開關播放清單',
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
