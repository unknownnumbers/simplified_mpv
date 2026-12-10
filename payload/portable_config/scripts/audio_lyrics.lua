local mp = require('mp')
local input = require('mp.input')
local options = require('mp.options')
local utils = require('mp.utils')

local cfg = {source_priority = 'embedded-first', font_size = 34}
local overlay = mp.create_osd_overlay('ass-events')
local max_bytes = 524288
local state_key = 'user-data/audio-lyrics'
local source_options = {embedded = '內嵌', sidecar = '外置 LRC'}
local source_order = {'embedded', 'sidecar'}
local sources = {}
local managed_audio, enabled = false, true
local current_choice = 'auto'
local session_priority
local active_source
local last_display

local function trim(line)
    return line:match('^%s*(.-)%s*$')
end

local function clean_text(text)
    if type(text) ~= 'string' or #text > max_bytes or text:find('%z') then return nil end
    return text:gsub('^' .. string.char(239, 187, 191), ''):gsub('\r\n', '\n'):gsub('\r', '\n')
end

local function stamp_ms(stamp)
    local minutes, seconds, dot, fraction = stamp:match('^(%d+):(%d%d?)([%.:]?)(%d*)$')
    if not minutes or #minutes > 6 or tonumber(seconds) >= 60 then return nil end
    if (dot == '') ~= (fraction == '') or #fraction > 3 then return nil end
    return tonumber(minutes) * 60000 + tonumber(seconds) * 1000
        + (tonumber(fraction) or 0) * 10 ^ (3 - #fraction)
end

local function parse_lyrics(raw)
    local text = clean_text(raw)
    if not text then return nil, nil end
    local seen, cues, plain = {}, {}, {}
    local offset, has_timed_text = 0, false
    for raw_line in (text .. '\n'):gmatch('([^\n]*)\n') do
        local line = trim(raw_line)
        local offset_value = line:lower():match('^%[offset:%s*([+-]?%d+)%s*%]$')
        if offset_value and #offset_value <= 9 then offset = tonumber(offset_value) end
        local times = {}
        while line:sub(1, 1) == '[' do
            local stamp, after = line:match('^%[([^%]]+)%]()')
            local ms = stamp and stamp_ms(stamp)
            if not ms then break end
            times[#times + 1] = ms
            line = line:sub(after)
        end
        if #times > 0 then
            -- Enhanced LRC syllable markers are displayed at line granularity.
            local text_line = trim(line:gsub('<%d+:%d%d[.:]?%d*>', '')):gsub('%c', ' ')
            for _, ms in ipairs(times) do
                local cue = seen[ms]
                if not cue then
                    cue = {ms = ms, lines = {}}
                    cues[#cues + 1], seen[ms] = cue, cue
                end
                if text_line ~= '' then
                    has_timed_text = true
                    cue.lines[#cue.lines + 1] = text_line
                end
            end
        elseif line ~= '' and not line:match('^%[%a[%w_%-]*:.*%]$') then
            plain[#plain + 1] = line:gsub('%c', ' ')
        end
    end
    if has_timed_text then
        table.sort(cues, function(a, b) return a.ms < b.ms end)
        for _, cue in ipairs(cues) do cue.ms = cue.ms - offset end
        return cues, nil
    end
    return nil, #plain > 0 and plain or nil
end

local function read_embedded()
    local tags, tagged_languages = {}, {}
    for key, value in pairs(mp.get_property_native('metadata', {})) do
        if type(value) == 'string' then
            local name = key:lower()
            tags[name] = value
            -- libavformat exposes language-tagged ID3 USLT frames as lyrics-eng, etc.
            if name:match('^lyrics%-[%w%-]+$') then tagged_languages[#tagged_languages + 1] = name end
        end
    end
    local keys = {'lyrics', 'syncedlyrics', 'synchronizedlyrics', 'unsyncedlyrics', 'uslt'}
    table.sort(tagged_languages)
    for _, name in ipairs(tagged_languages) do keys[#keys + 1] = name end
    local result = {}
    for _, key in ipairs(keys) do
        local cues, plain = parse_lyrics(tags[key])
        result.cues = result.cues or cues
        result.plain = result.plain or plain
        if result.cues and result.plain then break end
    end
    return result
end

local function read_sidecar()
    local path = mp.get_property('path', '')
    if path == '' or path:match('^%a[%w+.-]*://') then return {} end
    local stem = path:match('^(.-)%.[^./\\]+$')
    if not stem then return {} end
    local sidecar = stem .. '.lrc'
    local info = utils.file_info(sidecar)
    if not info or not info.is_file or info.size > max_bytes then return {} end
    local file = io.open(sidecar, 'rb')
    if not file then return {} end
    local data = file:read(max_bytes + 1)
    file:close()
    local cues, plain = parse_lyrics(data)
    return {cues = cues, plain = plain}
end

local function cue_at(cues, ms)
    local low, high = 1, #cues
    while low <= high do
        local mid = math.floor((low + high) / 2)
        if cues[mid].ms <= ms then low = mid + 1 else high = mid - 1 end
    end
    return cues[high] and cues[high].lines or {}
end

local function render()
    local visible = managed_audio and enabled and active_source ~= nil
    local pos = mp.get_property_number('time-pos')
    local lines = visible and pos and cue_at(sources[active_source].cues, math.floor(pos * 1000 + 0.5)) or {}
    local width, height = mp.get_osd_size()
    local res_y = 720
    local res_x = height and height > 0 and math.floor(res_y * width / height) or 1280
    local text = table.concat(lines, '\n')
    local display = {key = active_source, text = text, enabled = enabled, x = res_x}
    if last_display and last_display.key == display.key and last_display.text == display.text
        and last_display.enabled == display.enabled and last_display.x == display.x then
        return
    end
    last_display = display
    mp.set_property_native(state_key, {
        source = active_source,
        priority = source_order[1] .. '-first',
        enabled = enabled,
        cue = text,
        audio_only = managed_audio,
        embedded = not not (sources.embedded and sources.embedded.cues),
        sidecar = not not (sources.sidecar and sources.sidecar.cues),
    })
    if #lines == 0 then overlay:remove(); return end

    local rendered = {}
    for _, line in ipairs(lines) do
        rendered[#rendered + 1] = mp.command_native({'escape-ass', line})
    end
    overlay.res_x, overlay.res_y = res_x, res_y
    local fs = math.floor(math.max(12, math.min(80, cfg.font_size)))
    overlay.data = string.format('{\\an2\\pos(%d,%d)\\fs%d\\bord2\\shad0}',
        math.floor(res_x / 2), math.floor(res_y * .80), fs) .. table.concat(rendered, '\\N')
    overlay:update()
end

local function choose_source()
    active_source = nil
    if managed_audio then
        for _, name in ipairs(current_choice == 'auto' and source_order or {current_choice}) do
            if sources[name].cues then active_source = name; break end
        end
    end
    last_display = nil
    render()
end

local function update_options()
    local priority = session_priority or cfg.source_priority
    source_order = priority == 'sidecar-first' and {'sidecar', 'embedded'} or {'embedded', 'sidecar'}
    choose_source()
end
options.read_options(cfg, 'audio_lyrics', update_options)
update_options()

local function clear()
    input.terminate()
    managed_audio, sources, current_choice = false, {}, 'auto'
    choose_source()
end

mp.register_event('start-file', clear)
mp.register_event('end-file', clear)
mp.register_event('file-loaded', function()
    local tracks = mp.get_property_native('track-list', {})
    local has_audio = false
    for _, track in ipairs(tracks) do
        if track.type == 'audio' then has_audio = true end
        if track.type == 'video' and not track.albumart and not track.image then return end
    end
    if not has_audio then return end
    managed_audio = true
    sources = {embedded = read_embedded(), sidecar = read_sidecar()}
    if sources.embedded.cues or sources.sidecar.cues then
        for _, track in ipairs(tracks) do
            if track.type == 'sub' and track.external
                and (track['external-filename'] or ''):lower():match('%.lrc$') then
                -- The lyric overlay handles LRC. Keep unrelated subtitles in the track list.
                mp.commandv('sub-remove', track.id)
            end
        end
    end
    choose_source()
end)

mp.observe_property('time-pos', 'number', render)
mp.observe_property('osd-dimensions', 'native', render)
mp.register_event('seek', render)
mp.register_event('playback-restart', render)

for _, name in ipairs({'auto', 'embedded', 'sidecar'}) do
    mp.register_script_message(name, function()
        if not managed_audio then return end
        if name ~= 'auto' and not sources[name].cues then
            mp.osd_message('這個檔案沒有' .. source_options[name] .. '同步歌詞')
            return
        end
        current_choice, enabled = name, true
        choose_source()
        if active_source then mp.osd_message('歌詞來源: ' .. source_options[active_source]) end
    end)
end
for _, name in ipairs({'embedded', 'sidecar'}) do
    mp.register_script_message('prefer-' .. name, function()
        session_priority = name .. '-first'
        update_options()
        mp.osd_message('自動選擇: 優先' .. source_options[name])
    end)
end
mp.register_script_message('toggle', function()
    if not managed_audio then return end
    enabled = not enabled
    render()
    mp.osd_message(enabled and '同步歌詞: 開' or '同步歌詞: 關')
end)
mp.register_script_message('text', function()
    if not managed_audio then return end
    for _, name in ipairs(source_order) do
        if sources[name].plain then
            input.select({prompt = '非同步歌詞 - ' .. source_options[name],
                items = sources[name].plain, submit = function() end})
            return
        end
    end
    mp.osd_message('這個檔案沒有非同步歌詞')
end)
