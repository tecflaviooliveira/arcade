-- Comandos usados exclusivamente nas sessões temporárias de gravação.
local machine = manager.machine
if type(machine) == "function" then machine = manager:machine() end
local ioport = machine.ioport
if type(ioport) == "function" then ioport = machine:ioport() end

local fields = {}
for _, port in pairs(ioport.ports) do
    for label, field in pairs(port.fields) do fields[label] = field end
end

local function press(value, ...)
    for _, name in ipairs({...}) do
        local field = fields[name]
        if field then
            field:set_value(value and 1 or 0)
            return
        end
    end
end

local frame = 0
emu.register_frame_done(function()
    frame = frame + 1
    local phase = frame % 150
    press(phase >= 10 and phase < 14 and frame < 2500, "Coin 1")
    press(phase >= 30 and phase < 37, "1 Player Start", "P1 Start", "Start 1")
    press(frame % 9 < 5, "P1 Button 1")
    press(frame % 40 < 9, "P1 Button 2")
    press(frame % 140 < 29, "P1 Right")
    press(frame % 140 >= 70 and frame % 140 < 99, "P1 Left")
end, "vertical-arcade-preview")
