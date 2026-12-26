-- Title: Timed Reinforcements
-- What it shows: Shows a countdown timer, sends a reinforcement team when it ends, and notifies the player.
-- Change: Replace "Reinforcement Team" with your team name, 14 with your waypoint, and 180 with your delay in seconds.

function Start()
  Message("Reinforcements will arrive in three minutes.")
  StartCountdown(180)
  After(180, "SendReinforcements")
end

function SendReinforcements()
  StopCountdown()
  Flare(14)
  RadarPing(14)
  SendTeam("Reinforcement Team", 14)
  Message("Reinforcements have arrived!")
end
