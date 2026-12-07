# Anterra URP fork

This is URP 17.3.0 (Unity 6000.3, branch `6000.3/staging` of Unity-Technologies/Graphics, commit 557f6ac2) with the Anterra
2D shadow system from the old `Hamsly/UnityGraphics_81monkeys` fork (branch `Shadows`, based on URP 11.0.3).
The package is embedded, so it replaces the URP that Unity ships.

Everything outside the files listed below is stock URP 17.3. To move to a newer Unity, take the new URP
release, copy the "Added" files and the "Removed" deletions, then reapply the "Modified" changes.
Most modifications are marked with an `Anterra fork` comment.

## Unity 6.6 (branch `anterra-6000.6`)

This branch is `6000.6/staging` (URP 17.6.0, commit 47a1030e, identical to the URP in Unity 6000.6.11f1) with the
`anterra-6000.3` changes applied on top. Differences from the 6000.3 version:
- Compatibility Mode no longer exists, so everything under `URP_COMPATIBILITY_MODE` is gone: the deferred lighting
  path in `RendererLighting`, `Render2DLightingPass`, and the `Execute` methods. Projects must remove the
  `URP_COMPATIBILITY_MODE` scripting define.
- 6.6 moved the light scripts to `Runtime/2D/Lights/` and added a provider/sources system. Its light half is kept. Its
  shadow half (`Shadow2DProviderSource(s)`, `Shadow2DSource_ShapeEditor`, `Shadow2DSources_PropertyDrawer`,
  `ShadowCaster2DAssetPipeline`, and the `Shadows/Providers` and `Shadows/Shadow Provider Utility` folders) is removed
  like the 6.3 shadow providers, because it serves the stock `ShadowCaster2D`.
- `Light2DCullResult` uses 6.6's per-camera `Light2DManager.TryGetLights` with the fork's persistent-light handling;
  `DrawLight2DPass` is 6.6's (rendering layers, profiler markers) with the fork's deferred passes added.
- `GetInstanceID` is a compile error in 6.6: casters store `EntityId.ToULong(GetEntityId())` in `m_InstanceId` (now a
  `ulong`), static batches key textures by `EntityId`, and the layer shadow signature hashes entity ids.
- Unity's 2D GPU-skinned shadows, the 2D profiler's shadow statistics and the stock shadow caster editor don't apply to
  the fork's casters.

## Keeping the fork repository in sync

The game project uses this embedded copy. The same code also lives on branch `anterra-6000.3` of
`Hamsly/UnityGraphics_81monkeys` (path `Packages/com.unity.render-pipelines.universal`), which is where
Unity updates get merged. After changing anything here, copy the change to that branch and commit it there
too. From a clone with that branch checked out, this mirrors the package and leaves the repository's
`Tests` and `Documentation~` folders alone:

    robocopy <game>\Anterra\Packages\com.unity.render-pipelines.universal <clone>\Packages\com.unity.render-pipelines.universal /MIR /XD Tests "Documentation~" /XF Tests.meta

Then review `git status` in the clone before committing.

## Render paths

Both paths run the custom shadows:

- Compatibility Mode (`URP_COMPATIBILITY_MODE` defined, Unity 6.0 to 6.3): `Render2DLightingPass` and
  `RendererLighting.RenderLightSet` call `ShadowRendering.PrerenderShadows`.
- Render Graph (the only path in Unity 6.4+): `DrawShadow2DPass` calls `ShadowRendering.PrerenderShadows`
  from an unsafe pass and writes into the Render Graph's shadow textures.

## Added (from the old fork, namespaces moved to UnityEngine.Rendering.Universal)

- Runtime/2D/Shadows: ShadowCaster2D (replaces the stock caster), ShadowMeshCaster2D, ShadowSpriteCaster2D,
  ShadowCustomCaster2D, ShadowTile2D, TileMapShadowController, ShadowRealm2D, LitObjectController,
  ShadowPipelineRendererReference, ShadowUtility
- Runtime/Utility: QuadTree, IQuadTreeObjectBounds
- Runtime/External/LibTessDotNet, Runtime/SpriteUtilis.cs, Runtime/2D/Passes/Utility/CameraUtlity.cs
- Editor/2D/Shadows: caster editors, offset map editor and its icons
- Shaders/2D: ShadowMeshGroup2D, ShadowSpriteGroup2D, ShadowSpriteBasicGroup2D, ShadowPostRender,
  Shadow2DRemoveSelf, Sprite-Lit-Depth, Sprite-Lit-Depth-Transparent, Internal-GUITextureClipBlended,
  Include/OffsetMapUtility.hlsl, ShaderLibrary/ShadowsShared.hlsl, Textures/2D/OffsetMaps

All .meta files are the fork's, so existing scenes and prefabs keep their script and shader GUIDs.

## Removed

The stock shadow caster implementation (Runtime/2D/Shadows/ShadowProvider, its editors and
CastingSourceDropDown), because the fork's ShadowCaster2D takes its place. In the fork repository its tests
(Tests/Editor/ShadowCaster2DColliderCullingTests, Tests/Editor/ShadowCasterPathUndoTests,
Tests/Runtime/ShadowCaster2DTests) are removed too. The copy embedded in the game project has no Tests or
Documentation~ folders.

## Modified

- Light2D: `lightIsPersistent`, `Position`, the one time Z flip in OnValidate (`lightVersion`).
  Light2DAuthoring draws the height gizmo. Light2DEditor shows the Persistent toggle and the Z warning.
- Light2DCullResult: persistent lights skip culling. A layer is shadowed when a culled caster applies to it.
- LayerUtility: layers batch together only if the same culled casters apply to them (hashed per frame).
- Renderer2DData / Renderer2DResources / Renderer2DDataEditor: shadow materials, shaders and
  "Rebuild Materials".
- ShadowCasterGroup2D, ShadowCasterGroup2DManager, CompositeShadowCaster2D, ShadowRendering: fork versions.
- Render2DLightingPass, RendererLighting, Renderer2DRendergraph, DrawShadow2DPass: call the fork renderer.
- Shaders: CombinedShapeLightShared (light dodge blend, URP 11 `(color, mask, uv)` overload),
  LightingUtility (include guard, shadow formula, `SHAPE_LIGHT(n)` is a no-op because URP 17 declares the
  variables), Sprite-Lit-Default (`_LightDodge`), Normals2DCommon and SpriteNormalPass (camera facing normals).
- LightBatchingDebugger: reads the culled shadow casters.
- Light2D.Position is the world origin for persistent lights (as in the old fork, whose
  `PersistentPosition` was never set). RendererLighting uses it for the light matrix and position, so the
  sun and moon quads stay in front of the camera. Shadow projection still uses `transform.position`.
- Render2DLightingPass and Renderer2DRendergraph copy `_CameraSortingLayerTexture` once more after the
  last layer batch, unless the last batch already did (old fork commit c3d9a85026 "Post Render Layer
  copy"). Rain distortion samples this texture.

## Changes compared to the old fork

- A light whose range contains no shadow caster gets no shadow texture, no clear and no blur.
- The working texture and the caster ID texture are render textures kept between frames (reallocated when the
  size changes) instead of a temporary render target per light. Render Graph ignores a binding of several
  temporary render targets in its unsafe passes. Shadow textures have no depth buffer.
- Batching and "layer has shadows" checks are computed once per layer per frame instead of looping over
  every caster for every light and layer.
- Static casters that start before ShadowRealm2D initializes are now added to the static quadtree. The old
  fork subscribed to `ShadowRealm2D.OnInit` in a constructor that never ran. Duplicate inserts are ignored.
- Casters no longer get `Update`/`LateUpdate` messages. `ShadowCaster2DUpdater` runs them from two player
  loop systems (after the script Update and LateUpdate). Positions are read by one Burst transform job and
  bounds are only recomputed when a caster moved. Subclasses override `OnFrameUpdate` / `OnLateUpdate`
  instead of `Update` / `LateUpdate` (the game's `CreatureSpriteShadowController` does). Static casters only stay
  in the updater until their pending forced update has run; `ForceUpdate` adds them back. So a static caster no
  longer gets `OnFrameUpdate`, and a static sprite caster won't pick up size or direction changes made at runtime.
- The composite group lookup uses one `GetComponentsInParent` call instead of a `TryGetComponent` per ancestor.
- `GameObject.isStatic` is always false in a player. `ShadowCaster2DProcessScene` (Editor/2D) stores the
  flag in `m_StaticWhenBuilt` when a scene is built, so static casters stay static in builds. Casters in
  prefabs instantiated at runtime are not covered.
- Shadow caster IDs replace the stencil shadow groups (`Include/ShadowCasterID.hlsl`). While a light's shadows
  are drawn, a second target (R16G16_UNorm, cleared to 0) collects the lowest and highest caster ID of the shadows
  on each pixel, and a silhouette (Shadow2DRemoveSelf, MassVegetation's silhouette pass) removes the shadow only
  where all of it is its own caster's. The ID is the shadow group (`ShadowRendering.CasterID`), so the members of a
  `CompositeShadowCaster2D` share one. Single draws read the global `_ShadowCasterID`, batches a vertex
  attribute. All shadow shaders blend with `Max` (they used `Add` and the stencil to count each group once),
  write the ID to `SV_Target1`, and use one material per shader instead of one per group. The silhouettes are
  drawn after all shadows of the light, so the draw order no longer matters. Overlapping soft shadow edges are
  now as dark as the darker one instead of adding up. The old fork wrote the group index into the custom
  casters' materials before every draw, but command buffers read material values when they run, so every
  custom draw used the last value (cloud shadows skipped tall grass); custom casters no longer touch their
  materials.
- With the sprite data pre-pass, silhouettes come from its second target `_SpriteDataOwnerTexture` (R16_UNorm):
  `ShadowCaster2D` writes its caster ID to its silhouetted renderers with `SetShaderUserValue` (sprite, mesh,
  skinned mesh and tilemap renderers), the data passes write `unity_RendererUserValue` there (`SpriteDataOwner`),
  and Shadow2DRemoveSelf pass 1 removes every such caster's shadow in one camera quad per light. A caster still
  draws its own silhouettes when the pre-pass didn't run, when a silhouetted renderer's material has no
  `SpriteData` pass, when a renderer already holds another caster's ID (a renderer shared by several casters),
  and always for custom casters. The pre-pass only keeps the topmost sprite per pixel, so a sprite in front of a
  silhouette no longer has the silhouette's shadow removed from it, and the removal follows the data passes' 50%
  alpha coverage instead of the sprite's alpha. LucaVillage at night: 119 silhouette draws per frame become 37.
- Point lights (not persistent ones) clear and blur only their square on screen, plus a few texels, instead of
  the whole working and shadow textures (ShadowRendering.TryGetLightArea, passes 1 and 2 of ShadowPostRender).
  The rest of the shadow texture is left as it was, since the light never reads it. Falls back to the full
  screen path for other light types, rotated or perspective cameras and squares covering most of the screen.
- The shadow blur takes 9 bilinear samples instead of 25 point samples, with the same 1-4-6-4-1 kernel.
  `Blit` uses pass 0 only (it used -1, every pass).
- `StaticShadowBatches` merges static casters (Play Mode only), grouped by kind, shadow texture, sorting layers
  and a 16 unit grid cell. A batch is drawn once per light, when the light reaches any of its casters, with pass
  1 of the caster's shadow shader. Mesh casters become one world space mesh (TEXCOORD2 = shadow center and height,
  TEXCOORD3 = caster ID). Standing sprite casters become a point mesh (position = shadow center, TEXCOORD1 =
  `_ShadowInfo`, TEXCOORD2 = caster ID) that the geometry shader expands as for a single caster. A caster leaves
  its batch when it is disabled, destroyed, stops casting shadows, changes shape, height or texture, or is forced
  to update. Casters with a light filter, persistent casters, flat or reoriented sprite casters and custom casters
  are drawn on their own. Single mesh and sprite caster draws use pass 0 (they used -1).
- `TileMapShadowController` marks its runtime chunk casters static with `ShadowCaster2D.MarkStatic`, since
  `GameObject.isStatic` can't be set in a player.

## Sprite data pre-pass (first step of deferred lighting)

- `Shaders/2D/Include/SpriteData.hlsl`: offset map decoding shared by the depth sprite shaders' lit passes and their
  data passes, and the layout of the sprite data texture. `OffsetMapUtility.hlsl` got an include guard.
- `Sprite-Lit-Default` has an `AnterraSpriteData` pass (flat: no offset, coverage only). The game's depth sprite
  shaders (Overwrite, Screen-Space-Mask, Foliage, Foliage-Tilemap, On-Water-Surface, Texture-Distort,
  MassVegetation) have one too, always as their last pass so existing pass indices don't change (TallGrassController
  draws MassVegetation passes 0 and 1 by index).
- `SpriteDataPrepass` (Runtime/2D): draws those passes before the 2D lighting pass into
  `_SpriteDataTexture` (R16G16B16A16_SFloat, rg = vector to the lighting point, b = height, a = coverage), with
  the 2D renderer's sort order and each sprite's own depth and stencil state. Render Graph passes find it in
  `SpriteDataFrameData`. It runs for the cameras of a renderer with an enabled `SpriteDeferredLightingFeature`,
  and while `SpriteDataPrepass.Request` is held (the debug view), without deferred lighting.
- Data passes discard pixels below 50% alpha (`EncodeSpriteData`), so they write no depth there. The lit passes
  write depth over the whole sprite quad, which in the normal frame never hides later sprites, but in the pre-pass
  it cut boxes out of sprites drawn after a mostly transparent one (the player's quad under a tree's upper leaves).
  The Height debug view clips the same way.

## Deferred sprite lighting and shadow heights

- `SpriteDeferredLightingFeature` (Runtime/2D/SpriteDeferredLightingFeature.cs), a renderer feature of the 2D
  Renderer Data, turns it on for that renderer's game and scene view cameras and holds the settings
  (`SpriteDeferredLightingSettings`). Its `AddRenderPasses` enqueues the pre-pass with the settings; the 2D light
  pass reads whether it ran. It references the remap and AO shaders, so builds include them. The Sprite Height
  Debug window edits the settings of the features on the current pipeline asset's 2D renderers.
  `SpriteDeferredLighting.enabled` (default true) is a runtime switch for every renderer. Without the feature the
  game renders as before. Needs an orthographic camera without rotation; other cameras use the normal path.
- Point lights are evaluated per pixel at the pixel's lighting point (Light2D.shader `frag_point`, reading
  `_SpriteDataTexture`). Their quads are axis aligned and reach `maxSpriteHeight` world
  units above the light's area, for tall sprites whose lighting point is inside it.
- Freeform and sprite lights are drawn on the ground as before, then `SpriteDataLightRemap.shader` moves each light
  texture's value from the lighting point to the pixel (DrawLight2DPass `RenderDeferred`, RendererLighting
  `RenderLightsDeferred`). Their shadows are not height tested. Global lights need no remap.
- With `_SpriteDataLighting` = 1 the depth sprite shaders sample the light textures at their own pixel.
- Optional effects (settings of the feature):
  - `heightFalloff` (on by default): fades with the 3D distance to each pixel relative to the ground at the same
    spot, d'^2 = d^2 + (h - L)^2 - L^2, so the ground keeps its look and sprites are lit more near the light's height.
    Skipped for persistent lights.
  - `surfaceShading` (0 = off by default): Lambert from the surface direction the sprite data implies
    (`SpriteDataSurfaceNormal`), relative to the direction an unshaped pixel has (ground up, upright sprites facing
    the viewer), so flat ground and walls keep their look. Faded in over the first 4 pixels of height.
    `surfaceSmoothing` (3 px by default) averages the direction with one taken that many pixels apart (9 samples
    per lit pixel instead of 5).
  - `ambientOcclusion` (0 = off by default) and `ambientOcclusionRadius` (0.5 units): `SpriteDataAO.shader`, drawn
    after the pre-pass at full resolution (6 sample pairs, a rotation per world pixel, then a 5x5 blur that only
    mixes nearby 3D points), multiplied into every light texture after all deferred lights. The rotation is fixed to
    the world and the texture is full resolution so the occlusion doesn't flicker while the camera moves (a screen
    space rotation at half resolution did). Pairs on opposite sides of a
    pixel cancel on planes and slopes, small bumps are ignored, and it fades out with the pixel's height, so it
    darkens contact areas (wall and rock bases, the ground next to them, gaps between grass).
  - Both need the light's real position, so `_L2D_POSITION` is now `transform.position` for persistent lights too
    (it was the origin). Only normal map lighting read it, and every light in the project has normal maps disabled.
- Shadow textures store in alpha how high the shadow reaches above each ground point (`Include/ShadowHeight.hlsl`,
  8 world units over 1..255, alpha 0 = every height). Shadow shaders blend with `Max`. Mesh and standing
  sprite casters compute it per pixel with `ShadowRayHeight`: where the ray from the light past the caster's top meets
  a wall at that ground point. For a light above the caster that falls from the caster's height to 0 at the tip; for a
  light below its top (a held torch) it rises with distance, so walls behind the caster are shadowed fully. Flat
  sprite casters use their own height. The game's CharacterSpriteShadow does the same ray per pixel from the top of
  the sprite's silhouette in that column (plus 2 px), but follows its drawn shadow for lights below the top (see
  below), and MassVegetation writes the blade height.
  CloudShadows and TreeCanopyShadows write 0 (every height). Where a caster overlaps an overhead shadow the caster's
  height wins, so the overhead shadow is height tested there too.
- `APPLY_SHADOWS_AT_HEIGHT` (LightingUtility.hlsl) scales the shadow by how far the pixel is below that height, fading
  over `SHADOW_HEIGHT_SOFTNESS` centered on it. Pixels at height 0 (and every pixel outside deferred lighting) are
  always fully in the shadow, so shadows outside deferred lighting are unchanged.
- While deferred lighting is on, the shadow blur (ShadowPostRender) does not average alpha. Averaged, the soft edge of
  a low shadow (near its tip) rounded to 0, which means every height. A shadowed texel (r > 0) keeps its own height;
  the soft fringe outside every shadow takes the lowest height of the shadowed texels among the 5x5 it reads
  (`FringeShadowHeight`). It first took the highest height of the 5x5 everywhere, which gave a low shadow the height
  of a tall one up to two texels away: the player's shadow touching a wall's foot, next to the wall's own shadow,
  darkened the whole wall.
- The game's CharacterSpriteShadow height is `top - h * max(0.1, L - top) / max(0.1, L - h)` (h = this caster point,
  top = the column's silhouette top, L = light height, with the same 0.1 limit as its projection). For a light above
  the top this equals the ray from the light past the top. For a light below it (the held torch, 0.78 up, under the
  1 unit shadow mesh top) that ray rises without limit, about 3 units where the clamped shadow ends, while this falls
  to 0 at the shadow's drawn tip.
- Render Graph shadow textures are R8G8B8A8_UNorm (were B10G11R11_UFloatPack32) to have the alpha channel. The
  Compatibility Mode working texture clears to `Color.clear`.
- Not covered: particles and Shader Graph sprites (no data pass, lit at their own pixel), volumetric lights.

## Debug tools

- `SpriteHeightDebug` (Runtime/2D), `SpriteHeightDebug.shader` (Shaders/2D) and `SpriteHeightDebugWindow`
  (Editor/2D, menu Window/Anterra/Sprite Height Debug): draws the decoded sprite offset maps (height, lighting
  point, offset, coverage) over the Game and Scene views. The pass is enqueued per camera from
  `RenderPipelineManager.beginCameraRendering`, so no renderer asset changes. Decodes like
  Sprite-Lit-Depth-Overwrite, so sprites on the other depth shaders can show wrongly (Foliage materials have no
  `_DepthScale`, which reads as 0 under an override shader). The Prepass modes show _SpriteDataTexture, which
  each shader writes with its own decoding. Not in builds unless the shader is added to Always Included.
- More modes in the same window:
  - Stencil: the stencil value each pixel ends the frame with. The sprites are redrawn into the debug depth-stencil
    buffer with their own `_StencilRef`/`_StencilComp`/`_StencilPass`/`_zFail` and depth state (pass 3, no alpha
    clip, like the lit passes). Then 8 full screen quads (passes 4 to 11) each add one bit where the stencil has it,
    and the composite colors the value. Stencil written by other shaders (sprite masks, UI) is missing.
  - Silhouette Owners: `_SpriteDataOwnerTexture`, colored by caster ID.
  - Light Caster IDs and Light Shadow: one light's caster ID target and blurred shadow texture. While that light
    renders, `ShadowRendering` copies them (`DebugCapture`, per camera, only while one of these modes is on, for
    the chosen sorting layer or the last one). Caster IDs shows stripes where casters overlap and white checks where
    a silhouette removes the shadow. Light Shadow shows strength and height. The window follows the selected light
    and lists the light's casters with their ID colors (click one to select it). The views and the list use the same
    color per ID (`SpriteHeightDebug.IDColor`).
