Changelog
=====

## 1.1.0 - 2026-12-31

*Authored by Haï~*

This version needs a version of Basis which has the "Smooth Face Tracking" setting.

New additions:
- Face tracking which is updated too slowly is now smoothed, for the wearer and for the other players.
  - The gaze, the eyelids, the brows, and the mouth are measured separately. Only those which change too slowly are smoothed.
  - This can be changed in Tracker Settings, which now also shows how many updates and changes arrive per second.
- Eye tracking and face tracking can now be reset in Tracker Settings.
- A notification is shown when VRCFaceTracking seems slowed down by Windows 11, or when it keeps sending the same mouth and eyelids.

Modifications in existing HVR.Basis systems:
- Eye tracking and face tracking no longer turn off when nothing is received for a moment. They stay on until they are reset, or until switching between Desktop and VR.

Fixes:
- Fix closing the eyes was turning off eye tracking and face tracking.
- Fix eye tracking was staying on after taking off the headset, when the face tracking software keeps sending the last gaze.

## 1.0.4 - 2026-12-31

Fixes:
- Saved Vixxy settings are written to a second file first, so that a crash while saving no longer damages them. A save that failed is tried again.

## 1.0.3 - 2026-12-30

*Authored by Haï~*

New additions:
- OSCQuery now shows the addresses of the wearer's avatar, so that other programs can find them: those of Vixxy controls, and the inputs of HVR Calculate New Values that come from outside of the avatar.
  - Each has its type, its range, its current value, and the title of its menu item as the description.
  - Addresses which are provided by the system, measured, or calculated are not shown.

Modifications in existing HVR.Basis systems:
- Receiving OSC messages which have a single float or bool, such as face tracking, no longer allocates memory, and takes less time on the main thread.

Fixes:
- Fix a malformed OSC packet was filling the memory.
- Fix a tiny OSC packet could use gigabytes of memory for a moment, by announcing more data than it has.
- Fix a group of addresses subscribed by prefix was disappearing from OSCQuery when the last address subscribed in that group was removed.
- Fix types in OSCQuery were starting with a comma, which other programs do not recognize.
- Fix empty fields in OSCQuery were written as null, which some programs fail to read.
- Fix Vixxy controls without a chosen address were sharing the same value when their objects have the same name.
  - The first of these objects keeps its saved value. The others start from their default value.

## 1.0.2 - 2026-12-30

Fixes:
- When the headset itself reports how far each eye is open, both eyelids follow it separately, so winking works and closed eyes stay closed for other players.

## 1.0.1 - 2026-12-30

Fixes:
- The default face tracking definition files are loaded when the application starts. Before, the first avatar with a face loaded them and could freeze the application while other content was still loading.

## 1.0.0 - 2026-12-29

*Authored by Haï~*

New additions:
- Several Vixxy controls can now change the same object or property. The controls are applied as layers of BasisLayeredControl:
  - Each choice of a toggled object or a property now has an opacity. When it is off, the control leaves that object or property to the other controls for that choice.
  - Toggles and properties which have a choice with the opacity off take precedence over those which don't. Otherwise, the control that comes first in the hierarchy takes precedence.
  - When no control applies, the object or property goes back to its original state.
- Add Basis Mesh Regions: named regions of a renderer's mesh that Vixxy can hide and show at run time, in every Mesh LOD level.
  - New component BasisMeshRegionSelector (with its baked BasisMeshRegionData asset), new Vixxy property variant MeshRegion (a bool: true is shown), new "Regions" tab in the property editor.
  - A compute shader rewrites the mesh's own GPU index buffer once per frame, only when a region changed: triangles of a hidden region get the indices (0,0,0). Vertices, bones and blend shapes are not touched.
  - A mesh that only one component uses is changed in place; when a second component uses the same mesh, each works on its own copy and the shared mesh is put back.
  - Needs compute shaders (not available on WebGL). Any number of regions per mesh. The data is validated against the mesh before anything is written.
- Add material swaps in Vixxy: a Material property named m_Materials.Array.data[N] replaces the material of slot N of a renderer.
- Vixxy can now change the weight of Basis constraints, and the weight of each of their sources: a float property named weight, or sources.Array.data[N].weight for source N.
  - The names of these properties on the constraints of Unity (m_Weight and m_Sources.Array.data[N].weight) also work, as Basis replaces these constraints when an avatar loads.
- Add HVR Component Condition component.
  - A Component Condition can momentarily override the value of the Vixxy controls on its GameObject, based on whether any or all of some components are enabled or disabled.
  - A component is enabled when its GameObject is active in the hierarchy and its own enabled state, if it has one, is on. A Transform stands for its GameObject.
  - Conditions are evaluated every frame after BasisLayeredControl applied the layers; chained conditions settle within the frame (5 to 9 passes at most).
  - Works whatever the enabled state of the component or its GameObject.
  - Allowed in avatar content policy.
- Add HVR Calculate New Values component. It computes new addresses from other addresses, which Vixxy controls and other calculated values can then use. One component can calculate several values.
  - The calculation is a list of steps applied from top to bottom: start, add, subtract, multiply, divide, absolute value, ceil, floor, round, repeat (a modulo which also works below zero), remap with optional clamping, animation curve, cos, sin, tan, acos, asin, atan in radians, comparisons (greater, less, or equal), and boolean algebra (and, or, not, xor), where the result is 1 or 0. Steps which cannot change the result are skipped, such as what is multiplied by zero, or the other side of an "and" which is already false. The result when dividing by zero, or when tan, acos or asin have none, can be chosen. A step uses an address, a number, or the result of an earlier step.
  - The steps can be generated from a formula typed in the inspector, such as "MouthSmileLeft - MouthSmileRight". Names of face tracking, visemes, and addresses of the avatar are replaced with the actual address in the steps.
  - Changing the steps in the inspector also changes the formula.
  - It can be created from the inspector of a control, in the list of what activates it.
  - The inspector shows the range of the result, warnings, and the result of every step: with sliders in Edit Mode, and with the real values in Play Mode.
  - The inputs are networked, with a range which can be changed: 0 to 1 by default for addresses which nothing in the avatar provides, such as those from OSC. Each input can be set to not be synced; it still is if a control or another calculated value needs it to be. The result is not networked, as everyone computes it.
  - Values which use each other are computed in order, within the same frame. Values in a loop are ignored, and values that nothing uses are not computed.

Major modifications:
- **Breaking:** The network format of high frequency variables (e.g. face tracking) changes. Users of older versions and of this version do not receive those values correctly from each other.
- An address is now sent at high frequency when its value changes 120 times within 60 seconds, instead of 100 times over any period.
- An address sent at high frequency goes back to low frequency when its value has not changed for at least 60 seconds.

Modifications in existing HVR.Basis systems:
- Material properties are no longer changed using a MaterialPropertyBlock. They are now changed on material instances that belong to the renderer.
- Vixxy controls no longer depend on their own enabled state, or the active state of their GameObject and its parents.
- Vixxy controls whose address is the output of a calculated value are not networked, and their default value is not used.
- "Remember In This Avatar" now applies to all uploads of an avatar sharing the same Content Group. Existing saves are carried over to the group when the upload which made them is worn.
- Remove support for Color32 properties in Vixxy.

Fixes:
- Fix "Remember In This Tag" was saving a single value for all controls of a tag. The value is now saved per tag and address. Values saved by the previous behaviour are not restored.
- Fix too many addresses could be sent at high frequency. No more than 240 addresses are now sent at high frequency per avatar; the others stay at low frequency.
- Fix changes to the networked variables could be lost on bad connections.
- Fix a large number of high frequency variables was failing to be sent.
- Fix empty network updates were stalling the interpolation of values received from other users.
- Fix colors using Oklab interpolation were too dark, even when fully on one choice. They now match the colors picked in the choices.
- Fix HVRMeasure was ignoring the Custom space when measuring a distance, a speed or a raycast, and used world space instead.
- Fix the inspector of Vixxy controls was offering networking options for the output of a HVR Measure, which is never networked.
- Fix shader properties declared as Integer had no effect when changed by Vixxy. They are now changed like the other numbers, and rounded.

## 2025-05-21

*Authored by Haï~*

New additions:
- Add transition duration.
  - The input value of a control can now change over time or be processed by a filter. The following filters are provided: Smooth towards, linear move towards, and curve.
  - This processing is done locally; the value of the address itself does not change over time.
- Lipsync values are available as addresses to be read by Vixxy.
- Effects can be triggered based on the distance, angle, or rotation between objects.
  - Add HVR Measure component to avatar content policy.
- Changing Transform rotation, position, and scale is now permitted.
- In the editor, add a button to capture the current value of a property from the scene.

Major modifications:
- Migrate Face Tracking to use the same system as Vixxy.
    - FaceTrackingActivityRelay only triggers on addresses that start with FT/, as the migration of Face Tracking to the same system as Vixxy was causing a feedback loop.
    - The old systems have been removed.
- Network transmission of an address will now use server reduction if it changes value at least 100 times.

Modifications in existing HVR.Basis systems:
- Functional:
  - Sliders for controls that use multiple choices now fade between the choices. Previously, the slider would snap settings to the nearest whole number.
  - Addresses chosen automatically for controls now account for objects having the same name.
  - Value is clamped per-control between the minimum and the maximum choice value. This is done in preparation for high-frequency networking, where the value is clamped by technical necessity.
  - Handle quaternion properties represented as Euler angles, with Spherical or Euler interpolation.
- Usability:
  - When a Vixxy Control is created, the choices are named by default to "OFF" and "ON"
  - In the Toggle Objects UI, "Enable these when active" has been replaced with "Affect these objects" and now uses the same system as multiple choices.
  - In the Toggle Objects UI, toggles are now shown to the left.
  - In the Change Properties UI, "Inactive" and "Active" now use the same system as multiple choices.
  - In the Control UI, menu creation or the selection of an address is now done through a menu.
  - In the Control UI, choices are now always shown.
  - In the Menu editor UI, the menu settings are always shown.
  - Address and Networking have been moved to their own "Advanced Settings" tab since they don't need to be touched.
- Optimizations:
  - Minimum and maximum values for a control are now baked at runtime.
  - Avoid GetComponent call in Menu Item.
  - Reduce the size of some networking packets, as we can deduce the size of the last list in a packet.
  - Addresses are now transmitted in a byte instead of an ushort if there are 256 network addresses or less.

Fixes:
- Fix editor was unable to switch between object groups or delete one because a key already exists.
- Fix editor must not use the "GetComponent<SkinnedMeshRenderer>() is { } smr" syntax as this can return true despite the object not having a SkinnedMeshRenderer component.
- Fix rejoining or joining multiple servers with the same avatar was incorrectly not submitting the state of the avatar to other users.
- Workaround initialization packet was exceeding the maximum size when a large number of toggles was created.
  - The initialization packet is now chunked into groups of 10 toggles per packet.
- Fix HDR properties was using the wrong type.
- When a user requests initialization, the wearer sends the responses to that user instead of all users.
- Fix Toggle Objects sometimes did not show all objects being toggled.
- Fix adding a new object group should now produce an empty group without stray references of existing objects.

## 2025-05-02

*Authored by Haï~*

Modifications in existing HVR.Basis systems:
- The Basis Framework has changed the "My Avatar" settings tab and its API.
- Re-integrate Vixxy into the new "Avatar Customization" settings tab.

## 2026-05-01

*Authored by Haï~*

New additions:
- Add a toggle system for avatars using HVRVixxyControl, HVRVixxyMenuItem.
- The toggles are accessible in-game through "Settings > My Avatar" if at least one VixxyMenuItem component is present on the avatar.

Modifications in Basis SDK:
- The following types are now allowed in avatars: HVR.Vixxy.HVRVixxyControl, HVR.Vixxy.HVRVixxyMenuItem, and HVR.Vixxy.HVRVixxyAggregator.
- HVR.Vixxy.HVRVixxyAggregator is not implemented and cannot be used.

Modifications in existing HVR.Basis systems:
- The SettingsProvider avatar tab override now integrates with Vixxy menu items.
- Addresses and values can now be networked directly:
  - Add HVRVariableState to handle the networking of avatar state.
  - Add new packet types in AvatarMessageProcessing to support the networking of avatar state.
  - HVRAvatarComms now uses the networking carrier at index 1 (this means the second one) for networking messages related to avatar state.
  - HVRAvatarComms now holds a reference to a variable store which can be subscribed to (instead of AcquisitionService).
  - AcquisitionService now delegates to a variable store.
- Remove "Avatar" from the display name of the package, so that is now "HVR Basis Comms".
- HVRAddress is now a ScriptableObject.
- Calls to HVRLogging are no longer shown in the stack trace.
- Obsolete AcquisitionAssist and RandomAcquisition components have been removed.
- Unused JiggableSkinnedMeshRenderer class has been removed.

Editor modifications in existing HVR.Basis systems:
- Most HVR components now show additional information in Play Mode about their internal state.
    - HVRAvatarComms now shows all mutualized addresses and the corresponding values.
    - AcquisitionService now shows all registered addresses, the number of event listeners for each, and the last value.
    - OSCAcquisitionServer now shows all received addresses (OSC only) and how many messages have been received for each.
- Add icons to user-facing components.
