# Moonlight

A KSA mod: nights that are dark but not black. Code only. It changes no setting and no file of the game.

Owner, 2026-12-04: "is there a way to make KSA not pitch black at night?", then "what do you think about
adding starlight as well as night eyes as well as moonlight? lets add all 3 and see how it looks."

## What it does

| Part | What you see | Where |
| --- | --- | --- |
| Moonlight | The ground, the craft and buildings lit pale blue from the Moon's side. Strength follows the Moon's phase and how high it stands; a new Moon or a Moon below the horizon gives none. The same rule lights the Moon's night side from Earth. | `src/Night.cs` |
| Starlight | A weak light from overhead whenever the Sun is hidden by the body the camera is at, so a moonless night still shows shapes. | `src/Night.cs` |
| Night eyes | The picture gets brighter (3 times) as the Sun goes down and eases back at dawn. Off above 150 km, where the planet's lit edge is in view. | `src/Night.cs` |
| Shader line | One line of the game's mesh light shader is changed in memory, or meshes would not take a far light. | `src/ShaderFix.cs` |

Why each is built the way it is stands at the top of those two files.

## Build, install, try

    cd %USERPROFILE%\Documents\1d_personal_projects\KSA_Modding\Moonlight
    bash tools/deploy.sh --enable      # KSA must be closed

The log is `%USERPROFILE%\Documents\My Games\Kitten Space Agency\logs\Moonlight.log`. It must hold the
line "mesh light shader compiled with the far-light line changed". If it warns that the line was not
found, the game's shader has changed: the ground is still lit, meshes are not, and `ShaderFix.Find` needs
the new text of that line.

## Tuning in a running game

With KsaBridge loaded, the command `night` reads the state (how much night, which body shines, its phase
and height, the exposure) and sets any number of `Night.Tune` by name:

    night {"Moon": 0.03, "Star": 0.006, "Eyes": 2.5}
    night {"On": 0}          # the whole mod off, to compare
    night {"Force": 1}       # full night whatever the Sun does

Strengths are parts of sunlight: `Moon` 0.02 is a full Moon overhead on Earth, `Star` 0.004 is starlight
on level ground. A change made this way lasts until the game closes; the defaults are in `Night.Tune`.

## Seen in the game, and not

Seen 2026-12-04 at the Kilimanjaro runway, half Moon 49 degrees up: ground, trees, runway, buildings and
craft all show; with the Moon switched off the craft and the ground still show, dimly.

Not looked at yet: dusk and dawn, a full Moon, the Moon's surface under Earth's light, orbit, frame rate,
the small views (map, picture-in-picture). Other mods' glows and lamps get brighter with night eyes;
LaunchCatapult's light glows allow for it (`Lights.Tune.EyeComp`).

Known limits: the lights cast no shadows; clouds and the air itself are not lit; every body is given the
Moon's reflectance (0.12), because the game has none for them.
