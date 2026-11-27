# Environmental texture diffusion

Unity runs a five-second, 16 kHz environmental sound generator on a worker thread. Each route window first receives a human-rated NESSTI reference selected using the participant's target VA. The active sound pack supplies its scene-specific classes and trained weights. Each class generates a new candidate guided by the selected recording's relative energy over time. The route renderer evaluates the resulting candidates and corresponding vibrations. [Theme catalog](../../Assets/Resources/AffectToolkit/themes.json) · [Reference bank](../../Assets/Resources/AffectToolkit/reference_bank.json)

| Pack | Sound classes | Training clips / original recordings | Held-out clips / original recordings | Test denoising MSE | Diagonal baseline MSE |
|---|---|---:|---:|---:|---:|
| Moon Coast | Sea waves, wind, rain | 96 / 75 | 24 / 16 | 0.395719 | 0.451072 |
| Mountain woodland | Chirping birds, crickets, rain | 96 / 87 | 24 / 22 | 0.883574 | 0.758575 |

## Data and training

Both packs use Karol J. Piczak's ESC-50 environmental recordings. Within each pack, folds 1–4 train the model and fold 5 supplies the evaluation set. The script verifies that original recording IDs are disjoint across this split. Each pack has its own normalization, class centers and covariances. The shared rain category therefore has different learned statistics in each pack. ESC-50 distributes the full collection under CC BY-NC 3.0 and includes original recording credits. [ESC-50](https://github.com/karolpiczak/ESC-50) · [Source credits and license](https://github.com/karolpiczak/ESC-50/blob/33c8ce9eb2cf0b1c2f8bcf322eb349b6be34dbb6/LICENSE) · [Recording IDs and folds](https://github.com/karolpiczak/ESC-50/blob/33c8ce9eb2cf0b1c2f8bcf322eb349b6be34dbb6/meta/esc50.csv)

1. Divide five seconds into 25 frames. Extract the log RMS energy in nine frequency bands and retain ten cosine coefficients per band.
2. Standardize the resulting 90 coefficients using the training fold statistics. Fit the class means and regularized covariances for a linear Gaussian diffusion denoiser.
3. For each new candidate, start from seeded noise and run 40 deterministic DDIM reverse steps. Reconstruct the nine energy envelopes and use them to modulate bandpass-filtered noise carriers.

At inference, DDIM steps 31 and 40 use the retrieved reference. Its 25 RMS bins describe successive intervals of the complete, approximately one-second recording. Map those bins to five seconds, apply a 4% amplitude floor, take their logarithms, and remove their mean. At each guidance step, reconstruct the model's clean estimate and compute its own relative log-RMS contour from the nine band energies. Project the clipped difference into the ten temporal cosine coefficients. Add the resulting gain curve across all bands, with strengths 0.45 and 0.80 at the two steps. The sampled scene still supplies the relative spectral balance and carriers. This inference-time constraint uses the original ESC-50 weights. It transfers the reference's slow energy changes; its ability to transfer listeners' felt VA requires perceptual testing.

The model captures broad spectral texture and slow energy changes. Woodland bird and cricket sounds approximate the spectral texture of the recordings. Individual calls, tonal pitches and species identities require finer representations. On held-out woodland recordings the diagonal baseline achieved a lower denoising error. Both metrics measure recovery of injected noise at five noise levels, with eight shared noise draws per level. Listener recognition and felt affect require separate evaluation. [Coast evaluation](metrics.json) · [Forest evaluation](forest_metrics.json)

## Reproduce a pack

Run from the Unity project folder using Python 3.12 and the pinned scientific dependencies.

```powershell
$python = 'D:/AffectToolkitData/haptic-venv/Scripts/python.exe'
& $python -m pip install -r Training/haptic/requirements.txt
& $python -B Training/coast/generator.py train --theme forest --cache D:/AffectToolkitData/coast
& $python -B Training/coast/export_unity.py --theme forest
```

Use `--theme coast` to train or export Moon Coast. Omitting the flag also selects Moon Coast. The training program writes one NPZ and a fold evaluation report for the selected pack. Forest training stores its results in `forest_diffusion.npz` and `forest_metrics.json`. The exporter writes the catalog's resource path with the `.bytes` extension. The original coast workflow also writes six offline 6.4-second reference WAVs. To audition extra previews from either pack, run the following command with a separate output directory.

```powershell
& $python -B Training/coast/generator.py render --theme forest --seed 42 --output D:/AffectToolkitData/forest-audition
```

To generate five-second offline candidates with a specific reference, give the source ID from the bank, for example `render --theme forest --reference-id baby --seed 42 --output D:/AffectToolkitData/forest-with-reference`. Python and C# share the conditioning calculations but use different default random streams.

## Runtime and extending the catalog

Call `RouteSoundTheme.List()` to enumerate the installed themes, then `RouteSoundTheme.Load(id)` on the Unity main thread. A worker calls `theme.Generate(category, seed, referenceEnvelope)` to produce 80,000 signed mono samples. Each generation call owns its random and filter states. Reproduction uses the reference ID, reference-bank version, sound pack ID, model version, class and seed. The two-argument overload generates the original unguided baseline. [Theme loader](../../Assets/Scripts/RouteSoundTheme.cs) · [Shared sampler](../../Assets/Scripts/ToolkitTextureDiffusion.cs)

To add an ESC-50 sound pack, add an entry to `themes.json` with a unique ID and weights path, an environment ID, display name, version and ordered class names. Choose a supported visual environment or register a matching Unity scene renderer. Run the same training and export commands using the new ID, then rebuild Unity. Both the NPZ exporter and Unity loader validate the class order. The original coast NPZ is recognized by its pinned checksum. The `MCD2` binary includes the class names, decoder constants and trained statistics. The exported model files are 203,295 bytes for the coast and 203,304 bytes for the woodland.

## Numerical checks

For all three woodland classes the C# implementation was tested against an independent NumPy/SciPy decoding of the trained NPZ. For a fixed test latent the largest envelope difference was below 4.0e-16. With the same seed and noise stream, the largest waveform difference was below 5.9e-8 across 240,000 samples. Deliberately reordering catalog class labels caused the loader to reject the pack. At seed 15737 each of the three coastal waveforms from the general sampler matched its archived pre-theme PCM byte for byte.

The reference-guided C# and Python implementations produced band envelopes within 1.9e-15 for one shared latent, the same NESSTI reference and all six scene/class combinations. A separate probe compared the rendered C# audio with and without reference guidance using all 110 real reference envelopes, three classes per scene, and seeds 15737 and 271828. For each five-second candidate, RMS was measured over 25 equal bins before route crossfading. Reference and audio envelopes were independently peak-normalized, floored at 4%, log-transformed and mean-centered. Mean per-clip contour RMSE fell from 0.797 to 0.320 for coast and from 0.812 to 0.325 for woodland. All 1,320 paired comparisons improved on this acoustic measure. The six unguided waveforms at seed 15737 each matched the corresponding archived waveform byte for byte.
