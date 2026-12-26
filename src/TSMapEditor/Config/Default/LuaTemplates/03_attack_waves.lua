-- Title: Repeating Attack Waves
-- What it shows: Sends escalating attack waves using state so saved games remember the wave number, until a local variable is set.
-- Change: Replace "Wave Infantry", "Wave Tanks", waypoint "AP", and local variable "Enemy Base Destroyed".

local WaveTeams = { "Wave Infantry", "Wave Tanks" }

function StartWaves()
  state.waveIndex = 1
  After(60, "SendNextWave")
end

function SendNextWave()
  if GetLocal("Enemy Base Destroyed") ~= 0 then
    return
  end

  local teamName = WaveTeams[state.waveIndex]
  SendTeam(teamName, "AP")

  state.waveIndex = state.waveIndex + 1
  if state.waveIndex > #WaveTeams then
    state.waveIndex = 1
  end

  After(Random(60, 120), "SendNextWave")
end
