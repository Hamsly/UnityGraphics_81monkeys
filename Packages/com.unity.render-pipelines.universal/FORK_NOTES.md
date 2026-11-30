# Anterra URP fork

This is URP 17.3.0 (Unity 6000.3, branch `6000.3/staging` of Unity-Technologies/Graphics, commit 557f6ac2) with the Anterra
2D shadow system from the old `Hamsly/UnityGraphics_81monkeys` fork (branch `Shadows`, based on URP 11.0.3).
The package is embedded, so it replaces the URP that Unity ships.

Everything outside the files listed below is stock URP 17.3. To move to a newer Unity, take the new URP
release, copy the "Added" files and the "Removed" deletions, then reapply the "Modified" changes.
Most modifications are marked with an `Anterra fork` comment.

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
- The working texture (with stencil) is allocated once per frame instead of once per light. Shadow textures
  have no depth buffer.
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
- Shadow groups use stencil values 1..239. 240..255 are reserved for `ShadowCustomCaster2D`: each keeps one
  value and writes it to its material only when it differs. The old fork wrote the group index before every
  draw, but command buffers read material values when they run, so every custom draw used the last value.
  This made cloud shadows skip tall grass (WaterExampleScene in rain was lighter than in 2021).
- Point lights (not persistent ones) clear and blur only their square on screen, plus a few texels, instead of
  the whole working and shadow textures (ShadowRendering.TryGetLightArea, passes 1 and 2 of ShadowPostRender).
  The rest of the shadow texture is left as it was, since the light never reads it. Falls back to the full
  screen path for other light types, rotated or perspective cameras and squares covering most of the screen.
- The shadow blur takes 9 bilinear samples instead of 25 point samples, with the same 1-4-6-4-1 kernel.
  `Blit` uses pass 0 only (it used -1, every pass).
- Static `ShadowMeshCaster2D` members of a `CompositeShadowCaster2D` are merged into one world space mesh per
  set of sorting layers (`StaticShadowMeshBatch`), drawn once per light with pass 1 of ShadowMeshGroup2D. Each
  vertex carries its caster's shadow center and height in TEXCOORD2. The batch is rebuilt when a member is
  disabled, stops casting shadows or changes height. Members with a light filter, a non-readable mesh or
  another material type are still drawn on their own. Single mesh caster draws use pass 0 (they used -1).
- `TileMapShadowController` marks its runtime chunk casters static with `ShadowCaster2D.MarkStatic`, since
  `GameObject.isStatic` can't be set in a player.

## Sprite data pre-pass (first step of deferred lighting)

- `Shaders/2D/Include/SpriteData.hlsl`: offset map decoding shared by the depth sprite shaders' lit passes and their
  data passes, and the layout of the sprite data texture. `OffsetMapUtility.hlsl` got an include guard.
- `Sprite-Lit-Default` has an `AnterraSpriteData` pass (flat: no offset, coverage only). The game's depth sprite
  shaders (Overwrite, Screen-Space-Mask, Foliage, Foliage-Tilemap, On-Water-Surface, Texture-Distort,
  MassVegetation) have one too, always as their last pass so existing pass indices don't change (TallGrassController
  draws MassVegetation passes 0 and 1 by index).
- `SpriteDataPrepass` (Runtime/2D): while requested, draws those passes before the 2D lighting pass into
  `_SpriteDataTexture` (R16G16B16A16_SFloat, rg = vector to the lighting point, b = height, a = coverage), with
  the 2D renderer's sort order and each sprite's own depth and stencil state. Render Graph passes find it in
  `SpriteDataFrameData`. It runs while requested by the debug view or by deferred lighting.
- Data passes discard pixels below 50% alpha (`EncodeSpriteData`), so they write no depth there. The lit passes
  write depth over the whole sprite quad, which in the normal frame never hides later sprites, but in the pre-pass
  it cut boxes out of sprites drawn after a mostly transparent one (the player's quad under a tree's upper leaves).
  The Height debug view clips the same way.

## Deferred sprite lighting and shadow heights

- `SpriteDeferredLighting.enabled` (Runtime/2D/SpriteDataPrepass.cs, also a toggle in the Sprite Height Debug
  window) turns it on. Off by default, so the game renders as before. Needs an orthographic camera without
  rotation; other cameras use the normal path.
- Point lights are evaluated per pixel at the pixel's lighting point (Light2D.shader `frag_point`, reading
  `_SpriteDataTexture`). Their quads are axis aligned and reach `SpriteDeferredLighting.maxSpriteHeight` world
  units above the light's area, for tall sprites whose lighting point is inside it.
- Freeform and sprite lights are drawn on the ground as before, then `SpriteDataLightRemap.shader` moves each light
  texture's value from the lighting point to the pixel (DrawLight2DPass `RenderDeferred`, RendererLighting
  `RenderLightsDeferred`). Their shadows are not height tested. Global lights need no remap.
- With `_SpriteDataLighting` = 1 the depth sprite shaders sample the light textures at their own pixel.
- Shadow textures store in alpha how high the shadow reaches above each ground point (`Include/ShadowHeight.hlsl`,
  8 world units over 1..255, alpha 0 = every height). Shadow shaders blend alpha with `Max`. Mesh and standing
  sprite casters compute it per pixel with `ShadowRayHeight`: where the ray from the light past the caster's top meets
  a wall at that ground point. For a light above the caster that falls from the caster's height to 0 at the tip; for a
  light below its top (a held torch) it rises with distance, so walls behind the caster are shadowed fully. Flat
  sprite casters use their own height. The game's CharacterSpriteShadow does the same ray per pixel from the top of
  the sprite's silhouette in that column (plus 2 px), and MassVegetation writes the blade height.
  CloudShadows and TreeCanopyShadows write 0 (every height). Where a caster overlaps an overhead shadow the caster's
  height wins, so the overhead shadow is height tested there too.
- `APPLY_SHADOWS_AT_HEIGHT` (LightingUtility.hlsl) scales the shadow by how far the pixel is below that height, fading
  over `SHADOW_HEIGHT_SOFTNESS` centered on it. Pixels at height 0 (and every pixel outside deferred lighting) are
  always fully in the shadow, so shadows outside deferred lighting are unchanged.
- While deferred lighting is on, the shadow blur (ShadowPostRender) writes the highest alpha of the 5x5 texels it
  reads instead of their average. Averaged, the soft edge of a low shadow (near its tip) rounded to 0, which means
  every height.
- Render Graph shadow textures are R8G8B8A8_UNorm (were B10G11R11_UFloatPack32) to have the alpha channel. The
  Compatibility Mode working texture clears to `Color.clear`.
- Not covered: particles and Shader Graph sprites (no data pass, lit at their own pixel), volumetric lights.
  `SpriteDataLightRemap` is found with `Shader.Find`, so builds need it in Always Included Shaders.

## Debug tools

- `SpriteHeightDebug` (Runtime/2D), `SpriteHeightDebug.shader` (Shaders/2D) and `SpriteHeightDebugWindow`
  (Editor/2D, menu Window/Anterra/Sprite Height Debug): draws the decoded sprite offset maps (height, lighting
  point, offset, coverage) over the Game and Scene views. The pass is enqueued per camera from
  `RenderPipelineManager.beginCameraRendering`, so no renderer asset changes. Decodes like
  Sprite-Lit-Depth-Overwrite, so sprites on the other depth shaders can show wrongly (Foliage materials have no
  `_DepthScale`, which reads as 0 under an override shader). The Prepass modes show _SpriteDataTexture, which
  each shader writes with its own decoding. Not in builds unless the shader is added to Always Included.
