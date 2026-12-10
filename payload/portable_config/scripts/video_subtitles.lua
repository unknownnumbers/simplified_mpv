local mp = require("mp")
local utils = require("mp.utils")

local function basename_without_ext(path)
    local _, name = utils.split_path(path or "")
    return name:gsub("%.[^%.]+$", ""):lower()
end

local function has_any(text, terms)
    for _, term in ipairs(terms) do
        if text:find(term, 1, true) then return true end
    end
    return false
end

local function word(text, value)
    return text:find("%f[%w]" .. value .. "%f[%W]") ~= nil
end

local function classify_language(language, title)
    local tag = (language or ""):lower():gsub("_", "-")
    if tag == "cht" then return "traditional" end
    if tag == "chs" then return "simplified" end
    local primary = tag:match("^[^-]+")
    if primary == "en" or primary == "eng" then return "english" end

    local chinese = primary == "zh" or primary == "zho" or primary == "chi"
        or primary == "cmn" or primary == "yue"
    if chinese then
        local parts = "-" .. tag .. "-"
        if parts:find("-hant-", 1, true) then return "traditional" end
        if parts:find("-hans-", 1, true) then return "simplified" end
        if has_any(parts, {"-tw-", "-hk-", "-mo-"}) then return "traditional" end
        if has_any(parts, {"-cn-", "-sg-"}) then return "simplified" end
    elseif primary and primary ~= "und" and primary ~= "mul" then
        return "other"
    end

    local traditional = has_any(title, {"繁體", "繁体", "繁中", "正體", "正体",
        "traditional chinese", "chinese (traditional)", "zh-hant", "zh-tw", "zh-hk", "zh-mo"})
        or word(title, "cht")
    local simplified = has_any(title, {"简体", "簡體", "簡中", "简中",
        "simplified chinese", "chinese (simplified)", "zh-hans", "zh-cn", "zh-sg"})
        or word(title, "chs")
    if traditional and not simplified then return "traditional" end
    if simplified and not traditional then return "simplified" end
    if chinese or traditional or simplified or title:find("中文", 1, true)
        or word(title, "chinese") then
        return "chinese"
    end
    if word(title, "english") or word(title, "eng") or word(title, "en") then return "english" end
    if primary == "mul" then return "other" end
    return "unknown"
end

local priorities = {traditional = 1, simplified = 2, english = 3}
local initial_external = nil
local initial_auto_audio = false

local function video_file(tracks)
    for _, track in ipairs(tracks) do
        if track.type == "video" and not track.image and not track.albumart then
            return true
        end
    end
    return false
end

local function preferred(a, b)
    if not b then return true end
    if a.priority ~= b.priority then return a.priority < b.priority end
    local a_external, b_external = a.track.external == true, b.track.external == true
    if a_external ~= b_external then return a_external end
    local a_default, b_default = a.track.default == true, b.track.default == true
    if a_default ~= b_default then return a_default end
    return a.track.id < b.track.id
end

local function choose(tracks)
    local video_stem = basename_without_ext(mp.get_property("path"))
    local best_full, best_forced, generic, generic_count = nil, nil, nil, 0
    for _, track in ipairs(tracks) do
        if track.type == "sub" and (not track.external or initial_external[track.id]) then
            local stem = basename_without_ext(track["external-filename"])
            local suffix = stem:sub(1, #video_stem) == video_stem and stem:sub(#video_stem + 1) or ""
            local title = (track.title or ""):lower()
            if track.external and stem == video_stem then
                -- mpv may use the subtitle basename as its title. In this case
                -- the name of the video itself is not a language hint.
                local title_stem = basename_without_ext(title)
                if title_stem == stem or title == stem then title = "" end
            end
            local language = classify_language(track.lang, title .. " " .. suffix)
            local forced = track.forced or word(title, "forced") or word(suffix, "forced")
                or has_any(title, {"signs and songs", "signs only"})
            local priority = priorities[language]
            if priority then
                local item = {track = track, priority = priority}
                if forced then
                    if preferred(item, best_forced) then best_forced = item end
                elseif preferred(item, best_full) then
                    best_full = item
                end
            elseif not forced and language == "unknown" and track.external and stem == video_stem then
                generic, generic_count = track, generic_count + 1
            end
        end
    end
    if best_full then return best_full.track.id end
    if generic_count == 1 then return generic.id end
    if best_forced then return best_forced.track.id end
    return "no"
end

local function is_commentary(track)
    if type(track) ~= "table" then return false end
    local title = (track.title or ""):lower()
    return track.commentary == true or word(title, "commentary")
        or has_any(title, {"評論音軌", "评论音轨", "導演講評", "导演讲评", "導演評論", "导演评论",
            "オーディオコメンタリー"})
end

mp.add_hook("on_preloaded", 50, function()
    initial_external = nil
    initial_auto_audio = false
    local tracks = mp.get_property_native("track-list", {})
    if not video_file(tracks) then return end

    initial_external = {}
    for _, track in ipairs(tracks) do
        if track.type == "sub" and track.external then initial_external[track.id] = true end
    end

    local manual = mp.get_property_native("options/sub-files", {})
    if mp.get_property("options/sid", "auto") == "auto" and #manual == 0 then
        mp.set_property("file-local-options/sid", tostring(choose(tracks)))
    end
    initial_auto_audio = mp.get_property("options/aid", "auto") == "auto"
end)

mp.register_event("file-loaded", function()
    if not initial_auto_audio or not is_commentary(mp.get_property_native("current-tracks/audio")) then
        return
    end
    local choice
    for _, track in ipairs(mp.get_property_native("track-list", {})) do
        if track.type == "audio" and not is_commentary(track) then
            if not choice or (track.default and not choice.default) then choice = track end
        end
    end
    if choice then mp.set_property("file-local-options/aid", tostring(choice.id)) end
end)

mp.register_script_message("automatic", function()
    if not initial_external then return end
    local tracks = mp.get_property_native("track-list", {})
    if not video_file(tracks) then return end
    mp.set_property("secondary-sid", "no")
    mp.set_property("sid", tostring(choose(tracks)))
    mp.set_property_bool("sub-visibility", true)
end)

mp.register_script_message("off", function()
    if not initial_external then return end
    mp.set_property("secondary-sid", "no")
    mp.set_property("sid", "no")
end)
