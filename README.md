# Road Builder (Unity)

The road network tool behind the Road Builder demo on my portfolio, as a standalone Unity project.
Unity **6000.0.85f2**, Built-in Render Pipeline.

## Try it

1. Open the project in Unity 6000.0.85f2.
2. Open `Assets/Scenes/RoadBuilderSample.unity`: a small grid town with blocks of greybox buildings, street lights and road markings.
3. Select **Road Network** and use the Road Network tool in the Scene view (its Controls button lists the shortcuts) to add, drag, split and connect roads. The blocks, props and markings regenerate as you edit.
4. To start fresh: **GameObject > SF E-Seed > Road Network**.

## What's here

- `Assets/Roads/` is the tool, copied unchanged from my working project.
- Default materials the tool loads by path, so new road networks look right out of the box:
  - `Assets/SpookyFalls/Materials/SF_Road.mat`, `SF_Sidewalk.mat` and `Assets/_My/Materials/...`: plain stand-in materials made for this repo (the originals use third-party textures that can't be redistributed).
  - `Assets/SpookyFalls/Prefabs/SF_StreetLamp.prefab` with its materials and light-pool texture: my own street lamp.
- `Assets/Sample/`: the ground material and a small vertex-colour shader for the road markings.

## Not included

- Parked cars: the tool looks for vehicle prefabs from a paid asset pack (`Assets/PolygonSciFiCity`), which isn't included, so no cars are placed.
- Road Fence force-field materials aren't included; the fence add-on still works but has no materials until you assign some.
- The **Build City** button runs a pipeline from my game project that isn't part of this repo.
- The `road ...` commands for the Unity CLI need the `com.unity.pipeline` package (already in the manifest).
