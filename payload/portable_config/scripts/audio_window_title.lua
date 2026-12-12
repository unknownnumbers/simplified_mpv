local mp = require('mp')

local title_option = 'options/title'
local stopped_caption_property = 'user-data/audio-window-title/stopped-caption'
local original_title = mp.get_property(title_option, '')
local applied_title
local entry_id, audio_id, audio_caption
local loaded = false

local function queue_contains(id)
    for _, entry in ipairs(mp.get_property_native('playlist', {})) do
        if entry.id == id then return true end
    end
    return false
end

local function update_title()
    local current = mp.get_property(title_option, '')
    if current ~= applied_title then original_title = current end

    local label, template = nil, original_title
    if audio_id and mp.get_property_bool('idle-active') then
        if queue_contains(audio_id) then
            label = '已停止'
            if audio_caption then
                if mp.get_property(stopped_caption_property) ~= audio_caption then
                    mp.set_property(stopped_caption_property, audio_caption)
                end
                template = '${' .. stopped_caption_property .. '}'
            end
        end
    elseif audio_id and loaded then
        if mp.get_property_bool('eof-reached') then
            label = '已停止'
        else
            label = mp.get_property_bool('pause') and '已暫停' or '播放中'
        end
        if mp.get_property('media-title') then
            audio_caption = mp.command_native({'expand-text', original_title}) or audio_caption
        end
    end

    local title = label and ('[' .. label .. '] ' .. template) or template
    if title == current or mp.set_property(title_option, title) then applied_title = title end
end

local function classify_audio()
    if not loaded or mp.get_property_bool('idle-active') then return end
    local has_audio, has_video = false, false
    local tracks = mp.get_property_native('track-list', {})
    if #tracks == 0 then return end
    for _, track in ipairs(tracks) do
        if track.type == 'audio' then has_audio = true end
        if track.type == 'video' and not track.albumart and not track.image then has_video = true end
    end
    audio_id = has_audio and not has_video and entry_id or nil
    update_title()
end

mp.register_event('start-file', function(event)
    entry_id = event.playlist_entry_id
    loaded, audio_id, audio_caption = false, nil, nil
    update_title()
end)
mp.register_event('file-loaded', function()
    loaded = true
    classify_audio()
end)
mp.register_event('end-file', function()
    loaded = false
    update_title()
end)
mp.observe_property('track-list', 'native', classify_audio)
mp.observe_property('pause', 'bool', update_title)
mp.observe_property('idle-active', 'bool', update_title)
mp.observe_property('eof-reached', 'bool', update_title)
mp.observe_property('media-title', 'string', update_title)
mp.observe_property('playlist', 'native', update_title)
mp.observe_property(title_option, 'string', update_title)
