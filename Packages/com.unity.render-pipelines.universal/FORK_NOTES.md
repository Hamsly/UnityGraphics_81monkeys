# Anterra URP fork

This is URP 17.3.0 (Unity 6000.3, branch `6000.3/staging` of Unity-Technologies/Graphics, commit 557f6ac2) with the Anterra
2D shadow system from the old `Hamsly/UnityGraphics_81monkeys` fork (branch `Shadows`, based on URP 11.0.3).
The package is embedded, so it replaces the URP that Unity ships.

Everything outside the files listed below is stock URP 17.3. To move to a newer Unity, take the new URP
release, copy the "Added" files and the "Removed" deletions, then reapply the "Modified" changes.
Most modifications are marked with an `Anterra fork` comment.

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
