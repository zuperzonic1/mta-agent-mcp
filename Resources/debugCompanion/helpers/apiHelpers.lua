local apiKey

local function isValidKey(key)
    return type(key) == "string" and #key >= 16 and key ~= "default"
end

function verifyApiKey()
    if not isValidKey(apiKey) or not requestHeaders then
        return false
    end

    return requestHeaders["api-key"] == apiKey
end

function loadApiKey()
    local setting = get("@apiKey")
    apiKey = setting

    if not isValidKey(apiKey) then
        apiKey = nil
        outputServerLog("[debugCompanion] HTTP exports are disabled: set a real @apiKey (16+ chars) or run /generatekey as an admin.")
    end

    addCommandHandler("generatekey", generateApiKey, true, false)
end

function generateApiKey(player)
    if isValidKey(apiKey) then
        if player then
            outputChatBox("[debugCompanion] An API key is already configured.", player, 255, 200, 0)
        end
        return
    end

    local key = generateRandomString(32)
    set("@apiKey", key)
    apiKey = key

    outputServerLog("[debugCompanion] A new API key was generated and saved to settings.xml.")
    if player then
        outputChatBox("[debugCompanion] API key: " .. key, player, 255, 255, 255)
        outputChatBox("[debugCompanion] Copy it into the MCP serverHost apiKey setting.", player, 255, 255, 255)
    end
end

function generateRandomString(length)
    local charset = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"
    local randomString = ""
    for i = 1, length do
        local randomIndex = math.random(1, #charset)
        randomString = randomString .. charset:sub(randomIndex, randomIndex)
    end
    return randomString
end

loadApiKey()
