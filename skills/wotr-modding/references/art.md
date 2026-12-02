# Portraits and pictures

## Portraits

- The game reads custom portraits from `<game data>/Portraits/<id>/`: `Small.png` (185×242), `Medium.png`
  (330×432) and `Fulllength.png` (692×1024).
- Mod flow:
  1. Put source images (3:4, face in the upper middle, about 768×1024 or larger) in `art/raw/`.
  2. Select them in `art/portraits.json` (`{"selected": {"<id>": "<file>"}}`).
  3. `portrait_crop.py` (run by `deploy.py`) writes the three sizes as `Portraits/<prefix>_<id>/`.
  4. The bootstrap copies the folders into the game's `Portraits/` and binds them after blueprints load.
- A unit's `"Portrait": "<id>"` in content links it up. Portraits show in dialog for any unit with one, so give
  important NPCs portraits too, not just companions.
- `<prefix>_portrait <name>` prints how a unit's portrait resolves, if one doesn't show.

## Style

- Match the game's painted look: a painterly fantasy oil-portrait style, a three-quarter view, a muted
  background, and costume that fits Golarion. Photoreal portraits look out of place next to the base cast.
- Keep one style across all your portraits: the same prompt scaffold, model and settings. Vary only the
  character description.
- Check race features at the size shown in the game. Halflings, elves and humans get confused easily, so look
  at the ears and proportions.
- Show the user candidates side by side (a contact sheet) and let them pick. Taste is theirs.

## One route: local image generation

Any source works if the user has the rights to it: their own art, a commissioned artist, or a generator
whose terms allow the use. One example that worked well, entirely local on Apple Silicon:
- [mflux](https://github.com/filipstrand/mflux) with an open-weights model (Z-Image-Turbo, quantised to 4-bit,
  so it fits a machine with modest memory).
- Generate 2–4 seeds per character, then pick.
- Close the game while generating a batch: they compete for the GPU.

On other hardware, use whatever local or hosted generator the user prefers and whose terms allow the use. Don't
drive a consumer chat product through a browser to generate images, because that usually breaks its terms.
Check the model's licence before shipping its output.

## Loading-screen pictures

- Pictures from `loading_screens` show on local-area loads, in the game's loading-art aspect. Generate them wide
  (around 16:9) and keep the important content away from the edges.
- Keep anachronisms out: modern roads, glasses, clothing and signs.
- Keep them rare (a small `picture_chance`), and gate them on story progress so they don't spoil anything.
