local mp = require('mp')
local log = require('mp.msg')
local options = require('mp.options')
local utils = require('mp.utils')

local settings = {mode = 'window'}
local mode_property = 'user-data/playback-info/mode'
local visible_property = 'user-data/playback-info/visible'
options.read_options(settings, 'playback_info')
if settings.mode ~= 'overlay' then settings.mode = 'window' end
mp.set_property_native(mode_property, settings.mode)
mp.set_property_bool(visible_property, false)

local window_wanted, waiting_for_pipe = false, false
local window_running, window_ready, close_sent = false, false, false
local overlay_visible = false
local cache_history = {}
local cache_history_seconds = 60
local cache_sample_interval = 0.25
local cache_info

local function report_visibility()
    local visible = (settings.mode == 'overlay' and overlay_visible)
        or (settings.mode == 'window' and window_ready and window_wanted and not close_sent)
    mp.set_property_bool(visible_property, visible)
end

local function clock(seconds)
    if not seconds or not (seconds >= 0 and seconds < math.huge) then return nil end
    seconds = math.floor(seconds)
    return string.format('%02d:%02d:%02d', math.floor(seconds / 3600), math.floor(seconds / 60) % 60, seconds % 60)
end

local function bitrate(kind)
    local bits = mp.get_property_number(kind .. '-bitrate')
    if bits and bits > 0 then
        return bits >= 1000000 and string.format('%.2f Mb/s', bits / 1000000)
            or string.format('%.0f kb/s', bits / 1000)
    end
    return '-'
end

local function number_with_unit(value, format)
    if type(value) == 'number' and value > -math.huge and value < math.huge then return string.format(format, value) end
end

local function nonnegative_number(value)
    if type(value) == 'number' and value >= 0 and value < math.huge then return value end
end

local function reset_cache_history()
    cache_history, cache_info = {}, nil
end

local function sample_cache()
    if mp.get_property_bool('idle-active') then reset_cache_history(); return end
    cache_info = mp.get_property_native('demuxer-cache-state')
    local now = mp.get_time()
    while #cache_history > 0 and cache_history[1].time < now - cache_history_seconds do
        table.remove(cache_history, 1)
    end
    if not cache_info then return end
    local info = cache_info
    cache_history[#cache_history + 1] = {
        time = now,
        seconds = nonnegative_number(info['cache-duration']),
        bytesPerSecond = nonnegative_number(info['raw-input-rate']),
        bytes = nonnegative_number(info['fw-bytes']),
    }
end

local cache_timer = mp.add_periodic_timer(cache_sample_interval, sample_cache)
cache_timer:kill()

local function rate_property(property, format)
    local rate = mp.get_property_number(property, 0)
    if rate > 0 then return number_with_unit(rate, format) end
end

local function sample_rate(params)
    return params and params.samplerate and string.format('%g kHz', params.samplerate / 1000)
end

local function dimensions(params)
    return params and params.w and params.h and string.format('%d x %d', params.w, params.h)
end

local function summary(...)
    local values = {}
    for i = 1, select('#', ...) do
        local value = select(i, ...)
        if value and value ~= '' and value ~= '-' then values[#values + 1] = value end
    end
    return table.concat(values, ' / ')
end

local function track_name(track)
    if not track or not track.id then return nil end
    local parts = {'#' .. track.id}
    if track.lang then parts[#parts + 1] = track.lang end
    if track.title then parts[#parts + 1] = track.title end
    if track.external then parts[#parts + 1] = '外掛' end
    return table.concat(parts, ' / ')
end

local function filters(property)
    local active = {}
    for _, filter in ipairs(mp.get_property_native(property, {})) do
        if filter.enabled ~= false and filter.name then active[#active + 1] = filter.name end
    end
    if #active > 0 then return table.concat(active, ', ') end
end

local last_device, device_description
local function audio_device()
    local device = mp.get_property('audio-device')
    if not device or device == 'auto' then return '系統預設 (auto)' end
    if device ~= last_device then
        last_device, device_description = device, device
        for _, item in ipairs(mp.get_property_native('audio-device-list', {})) do
            if item.name == device then device_description = item.description or device; break end
        end
    end
    return device_description
end

local function add_audio(add, track, decoded, output)
    add('音軌', track_name(track))
    add('音訊編碼', track.codec or mp.get_property('audio-codec-name'))
    add('解碼器', mp.get_property('audio-codec'))
    add('音訊位元率', bitrate('audio'))
    add('取樣率', sample_rate(decoded))
    add('聲道', decoded and decoded['channel-count'])
    add('聲道配置', decoded and decoded.channels)
    add('解碼樣本格式', decoded and decoded.format)
    add('音訊輸出', mp.get_property('current-ao'))
    add('音訊裝置設定', audio_device())
    add('獨占輸出設定', mp.get_property_bool('audio-exclusive') and '開啟' or '關閉')
    add('輸出取樣率', sample_rate(output))
    add('輸出聲道配置', output and output.channels)
    add('輸出樣本格式', output and output.format)
    local volume = mp.get_property_number('volume')
    if volume then
        add('音量', string.format('%g%%', volume) .. (mp.get_property_bool('mute') and ' (靜音)' or ''))
    end
    local delay = mp.get_property_number('audio-delay')
    add('音訊延遲', delay and number_with_unit(delay * 1000, '%+g ms'))
    add('音訊濾鏡', filters('af'))
end

local function add_video(add, track, decoded, filtered, target)
    local params = decoded or filtered
    add('視訊軌', track_name(track))
    add('視訊編碼', track.codec or mp.get_property('video-format'))
    add('解碼器', mp.get_property('video-codec'))
    add('視訊位元率', bitrate('video'))
    local decoder = mp.get_property('hwdec-current')
    add('解碼方式', decoder == 'no' and '軟體解碼' or decoder)
    add('解析度', dimensions(params))
    add('畫面比例', params['aspect-name'] or number_with_unit(params.aspect, '%.3f:1'))
    add('來源影格率', rate_property('container-fps', '%.3f fps'))
    add('估計影格率', rate_property('estimated-vf-fps', '%.2f fps'))
    add('像素格式', params['hw-pixelformat'] or params.pixelformat)
    add('色彩原色', params.primaries)
    add('轉換曲線', params.gamma)
    add('色彩矩陣', params.colormatrix)
    add('訊號範圍', params.colorlevels)
    add('色度取樣位置', params['chroma-location'])
    add('HDR10 最高內容亮度', number_with_unit(params['max-cll'], '%g cd/m²'))
    add('HDR10 最高影格平均亮度', number_with_unit(params['max-fall'], '%g cd/m²'))
    add('濾鏡後解析度', dimensions(filtered))
    add('視訊濾鏡', filters('vf'))
    if target then
        add('渲染目標大小', dimensions(target))
        add('渲染目標原色', target.primaries)
        add('渲染目標曲線', target.gamma)
    end
end

local render_phases = {{'fresh', '新影格渲染'}, {'redraw', '重繪'}}

local function add_video_performance(add, has_audio)
    add('視訊輸出', mp.get_property('current-vo'))
    add('圖形後端', mp.get_property('current-gpu-context'))
    local displays = mp.get_property_native('display-names', {})
    if #displays > 0 then add('顯示器', table.concat(displays, ', ')) end
    add('顯示更新率', rate_property('display-fps', '%.2f Hz'))
    add('估計顯示更新率', rate_property('estimated-display-fps', '%.2f Hz'))
    add('視訊同步模式', mp.get_property('video-sync'))
    local sync = has_audio and mp.get_property_number('avsync')
    add('影音同步差', sync and number_with_unit(sync * 1000, '%+.1f ms'))
    add('掉格數', mp.get_property_number('frame-drop-count'))
    add('解碼掉格數', mp.get_property_number('decoder-frame-drop-count'))
    if mp.get_property_bool('display-sync-active') then
        add('時序偏差影格數', mp.get_property_number('mistimed-frame-count'))
        add('估計延遲影格數', mp.get_property_number('vo-delayed-frame-count'))
    end
end

local function render_timings(add)
    local passes = mp.get_property_native('vo-passes', {})
    local rows = {}
    for _, stage in ipairs(render_phases) do
        local phase = stage[1]
        local entries = passes[phase] or {}
        local total_last, total_average = 0, 0
        for index, pass in ipairs(entries) do
            local samples = {}
            local measured = pass.samples or {}
            for i = math.max(1, #measured - 119), #measured do
                local time = nonnegative_number(measured[i])
                if time then samples[#samples + 1] = time / 1e6 end
            end
            local last, average, peak = (pass.last or 0) / 1e6, (pass.avg or 0) / 1e6, (pass.peak or 0) / 1e6
            rows[#rows + 1] = {kind = phase, index = index, name = pass.desc or ('階段 ' .. index),
                last = last, avg = average, peak = peak, samples = samples}
            total_last, total_average = total_last + last, total_average + average
        end
        if #entries > 0 then
            add(stage[2], string.format('最近 %.3f ms / 平均 %.3f ms', total_last, total_average))
        end
    end
    return rows
end

local function cache_time(value)
    if type(value) ~= 'number' then return nil end
    local timestamp = clock(math.abs(value))
    if timestamp then return (value < 0 and '-' or '') .. timestamp end
end

local function add_cache_performance(add, info)
    if not info then return end
    local reader, finish = cache_time(info['reader-pts']), cache_time(info['cache-end'])
    if reader or finish then add('封包緩衝區間', (reader or '-') .. ' - ' .. (finish or '-')) end
    local seek = cache_time(info['debug-seeking'])
    local state = seek and ('跳轉至 ' .. seek) or (info.eof and '已讀至結尾')
        or (info.underrun and '緩衝不足') or (info.idle and '暫停預讀') or '讀取中'
    add('預讀狀態', state)
    add('預讀時長', number_with_unit(info['cache-duration'], '%.2f s'))
    local rate = nonnegative_number(info['raw-input-rate'])
    if rate then add('讀取速率', string.format('%.1f KiB/s', rate / 1024)) end
    add('記憶體緩衝總量', info['total-bytes'] and utils.format_bytes_humanized(info['total-bytes']))
    add('前向緩衝', info['fw-bytes'] and utils.format_bytes_humanized(info['fw-bytes']))
    if mp.get_property_bool('cache-on-disk') then
        add('磁碟緩衝', info['file-cache-bytes'] and utils.format_bytes_humanized(info['file-cache-bytes']))
    end
    if mp.get_property_bool('paused-for-cache') then
        add('緩衝進度', number_with_unit(mp.get_property_number('cache-buffering-state'), '%.0f%%'))
    end
    add('媒體跳轉次數', info['debug-low-level-seeks'])
    add('串流跳轉次數', info['debug-byte-level-seeks'])
    for index, range in ipairs(info['seekable-ranges'] or {}) do
        local first, last = cache_time(range.start), cache_time(range['end'])
        if first and last then add('快取範圍 ' .. index, first .. ' - ' .. last) end
    end
end

local function report()
    if not window_ready or close_sent then return end
    local rows, timings, section = {}, {}, 'playback'
    local function add(label, value)
        if value and value ~= '' then rows[#rows + 1] = {label, tostring(value), section} end
    end

    if mp.get_property_bool('idle-active') then
        add('狀態', '已停止')
    else
        local state = mp.get_property_bool('pause') and '已暫停'
            or (mp.get_property_bool('paused-for-cache') and '緩衝中' or '播放中')
        add('狀態', state)
        local filename, title = mp.get_property('filename'), mp.get_property('media-title')
        add('曲目', title)
        if filename ~= title then add('檔名', filename) end
        add('容器格式', mp.get_property('file-format'))
        add('檔案大小', mp.get_property_osd('file-size'))
        local elapsed = clock(mp.get_property_number('time-pos'))
        local duration = clock(mp.get_property_number('duration'))
        add('播放時間', elapsed and (duration and elapsed .. ' / ' .. duration or elapsed))
        add('倍速', number_with_unit(mp.get_property_number('speed'), '%.3g×'))
        local position, count = mp.get_property_number('playlist-pos-1'), mp.get_property_number('playlist-count', 0)
        if position and count > 1 then add('清單位置', string.format('%d / %d', position, count)) end
        add('章節', mp.get_property('chapter-metadata/by-key/title'))
        local tracks = mp.get_property_native('current-tracks', {})
        add('主字幕', track_name(tracks.sub))
        add('第二字幕', track_name(tracks.sub2))

        local audio, output = mp.get_property_native('audio-params'), mp.get_property_native('audio-out-params')
        local video, filtered = mp.get_property_native('video-params'), mp.get_property_native('video-out-params')
        local has_video = (video or filtered) and not (tracks.video and tracks.video.albumart)
        local has_audio = audio or output
        if has_video then
            add('視訊', summary(tracks.video and tracks.video.codec, dimensions(video or filtered),
                rate_property('container-fps', '%g fps'), bitrate('video')))
        end
        if has_audio then
            local params = audio or output
            add('音訊', summary(tracks.audio and tracks.audio.codec, sample_rate(params), params.channels, bitrate('audio')))
        end
        section = 'video'
        if has_video then add_video(add, tracks.video or {}, video, filtered, mp.get_property_native('video-target-params')) end
        section = 'audio'
        if has_audio then add_audio(add, tracks.audio or {}, audio, output) end
        section = 'performance'
        if has_video then
            add_video_performance(add, has_audio)
            timings = render_timings(add)
        end
        add_cache_performance(add, cache_info)
    end

    local data = utils.format_json(rows)
    if data then mp.commandv('script-message', 'portable-playback-info-data', data) end
    local performance = utils.format_json({render = timings, cache = cache_history})
    if performance then mp.commandv('script-message', 'portable-playback-info-performance', performance) end
end

local function update_window()
    if window_wanted and not window_running and not waiting_for_pipe then
        waiting_for_pipe = true
        mp.commandv('script-message-to', 'playlist_panel', 'acquire-info-pipe')
    elseif not window_wanted and window_ready and not close_sent then
        close_sent = true
        mp.commandv('script-message', 'portable-playback-info-close')
    end
    if window_wanted and window_ready and not close_sent then
        if not cache_timer:is_enabled() then sample_cache(); cache_timer:resume() end
    else
        cache_timer:kill()
        reset_cache_history()
    end
    report_visibility()
end

mp.register_script_message('helper-pipe', function(pipe)
    if not waiting_for_pipe then return end
    waiting_for_pipe = false
    local executable = mp.find_config_file('helpers/PlaylistPanel.exe')
    if not window_wanted or not executable or not pipe or pipe == '' then
        mp.commandv('script-message-to', 'playlist_panel', 'release-info-pipe')
        if window_wanted then mp.osd_message('無法開啟播放資訊視窗') end
        window_wanted = false
        return
    end

    window_running = true
    mp.command_native_async({
        name = 'subprocess', args = {executable, '--live-info', pipe, tostring(utils.getpid())},
        playback_only = false,
    }, function(ok, result, err)
        local status = result and result.status
        if not ok or (status ~= 0 and status ~= 10) then
            log.error('Playback info window failed: ' .. tostring(err or status))
            mp.osd_message('播放資訊視窗無法開啟或已中斷')
            window_wanted = false
        elseif status == 0 then
            -- A close request can cross a click on the native close button.
            window_wanted = close_sent and not window_wanted
        end
        window_running, window_ready, close_sent = false, false, false
        mp.commandv('script-message-to', 'playlist_panel', 'release-info-pipe')
        update_window()
    end)
end)

mp.register_script_message('window-ready', function()
    if not window_running then return end
    window_ready = true
    update_window()
    report()
end)
mp.register_script_message('refresh', report)
mp.register_event('start-file', reset_cache_history)
mp.register_event('file-loaded', function()
    if cache_timer:is_enabled() then sample_cache() end
    report()
end)
mp.observe_property('idle-active', 'bool', function(_, idle)
    if idle then reset_cache_history() end
    report()
end)
mp.observe_property('pause', 'bool', report)

local function toggle_overlay()
    mp.commandv('script-binding', 'stats/display-stats-toggle')
    overlay_visible = not overlay_visible
    report_visibility()
end

local function save_mode(mode)
    local path = mp.command_native({'expand-path', '~~/script-opts/playback_info.conf'})
    local file, err = io.open(path, 'ab')
    if file then
        local written, write_error = file:write('\nmode=' .. mode .. '\n')
        local closed, close_error = file:close()
        if written and closed then return true end
        err = write_error or close_error
    end
    log.warn('Could not save playback info mode: ' .. tostring(err))
    mp.osd_message('無法儲存播放資訊顯示方式')
    return false
end

local function set_mode(mode)
    if (mode ~= 'window' and mode ~= 'overlay') or settings.mode == mode or not save_mode(mode) then return end
    settings.mode = mode
    mp.set_property_native(mode_property, mode)

    local visible = window_wanted or overlay_visible
    if overlay_visible then toggle_overlay() end
    window_wanted = visible and mode == 'window'
    update_window()
    if visible and mode == 'overlay' then toggle_overlay() end
    mp.osd_message(mode == 'window' and '播放資訊: 獨立視窗' or '播放資訊: 畫面內')
end

mp.register_script_message('set-mode', set_mode)
mp.register_script_message('toggle-mode', function() set_mode(settings.mode == 'window' and 'overlay' or 'window') end)
mp.register_script_message('toggle', function()
    if settings.mode == 'overlay' then
        toggle_overlay()
    else
        window_wanted = not window_wanted
        update_window()
    end
end)
