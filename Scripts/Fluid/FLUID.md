# The 2D fluid

`FluidSim2D` is a reusable GPU fluid: moving air, smoke, dye, stirred liquid, in a plane. It follows Mark J. Harris, *Fast Fluid Dynamics
Simulation on the GPU* (GPU Gems, chapter 38), which builds on Jos Stam's Stable Fluids. Try it in **FluidLab** (Marching Cubes / Labs / Build
FluidLab, then Play).

## A step, in the chapter's order

| Step | Kernel | |
|---|---|---|
| advect | `CSAdvectVelocity`, `CSAdvectDye` | look back along the velocity, take what was there: stable at any time step |
| diffuse | `CSDiffuse` | viscosity, Jacobi, alpha = dx^2 / (nu dt), beta = 4 + alpha; skipped at 0 |
| add forces | `CSSplat*`, `CSCurl`, `CSForces` | gaussian pushes, vorticity confinement, buoyancy (heat lifts, smoke weighs) |
| pressure | `CSDivergence`, `CSPressure` | Jacobi, alpha = -dx^2, beta = 4, from 0, 40 iterations |
| project | `CSProject` | subtract the pressure gradient: what flows into a cell flows out of it |

Walls are no-slip with no pressure difference across them, on the box and on obstacles of any shape (`SetSolid`; at least two cells thick).

Added to the chapter, off by default: open edges with an inflow, a warm-started pressure, drag (`CSDrag`: things air passes through, the mask's
alpha), a sharper filter for carrying the velocity, no dye, a grid that moves along (`Shift`), and a **background wind** (`SetBackground`): the
fluid is then only the difference from it. The wind round the viewer uses these (`Scripts/Wind/WIND.md`, Fluid mode).

## Using it

    var air = new FluidSim2D(fluid2DCompute, 256, 256, 0.25f, settings);   // cells, metres per cell
    air.SetSolid(mask);                       // r > 0.5 solid, gb its velocity
    air.Add(at, radius, velocity, dye, heat); // before Step
    air.Step(1f / 60f);                       // fixed steps
    material.SetTexture("_Wind", air.Velocity);   // rg m/s; also Dye, Pressure, Solid
    air.Dispose();

## What it cannot do

One fluid that fills its box. No water surface, no depth, no running downhill: rivers and lakes are `WaterField`'s. It can stir things on or in
the water (foam, dye, currents round a stone). It is flat: smoke seen from all sides needs the same steps on a 3D grid.
