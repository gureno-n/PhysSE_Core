"""Offline development calibration tool only. Uses external NVIDIA Warp (Apache-2.0) outside PhysSE_Core runtime/distribution; zero runtime dependency in C# PhysSE.Core.

Requires Python, numpy and warp-lang==1.20.1; no downloads or runtime integration.
Run: python tools/warp_calibration/calibrate_sheet_buckling.py --out results.json
The 1D model is a unit-width pinned Euler-Bernoulli bending chain with a
modal double-well snap potential and compliant axial release (no Eh springs).
Acoustics are a compact baffled-patch radiation approximation, not resolved air.
First-run Warp compilation is included in elapsed time; a 15 s wall-clock limit
cannot be guaranteed across CPU models, drivers, or empty compilation caches.
"""

import argparse
import contextlib
import json
import math
import sys
import time

import numpy as np
import warp as wp

N = 24
CASES = 24
SAMPLES = 1024
SUBSTEPS = 64
RHO_AIR = 1.225
C_AIR_TRUE = 0.37
NU = 0.30
WIDTH = 0.05


@wp.kernel
def initialize(p: wp.array2d(dtype=wp.float32),
               x: wp.array2d(dtype=wp.vec2), v: wp.array2d(dtype=wp.vec2)):
    c = wp.tid()
    length = p[c, 3]
    rate = p[c, 7]
    # Bounded release energy above the double-well barrier, even for slow sheets.
    kick = 0.08 * length * rate * (1.0 + 0.25 * p[c, 4] / (p[c, 4] + rate))
    for j in range(24):
        shape = wp.sin(3.14159265359 * wp.float32(j) / 23.0)
        x[c, j] = wp.vec2(length * wp.float32(j) / 23.0, 0.08 * length * shape)
        v[c, j] = wp.vec2(0.0, -kick * shape)
    x[c, 0] = wp.vec2(0.0, 0.0)
    x[c, 23] = wp.vec2(length, 0.0)
    v[c, 0] = wp.vec2(0.0, 0.0)
    v[c, 23] = wp.vec2(0.0, 0.0)


@wp.kernel
def advance(p: wp.array2d(dtype=wp.float32), x: wp.array2d(dtype=wp.vec2),
            v: wp.array2d(dtype=wp.vec2), old: wp.array2d(dtype=wp.vec2),
            force: wp.array2d(dtype=wp.vec2), traces: wp.array3d(dtype=wp.float32),
            sample: int):
    c = wp.tid()
    length = p[c, 3]
    rigidity = p[c, 5]
    dt = p[c, 8]
    dx = length / 23.0
    mass = p[c, 6] * dx
    kb = rigidity / (dx * dx * dx)
    w0 = 0.08 * length
    # Discrete first-mode bending eigenvalue; the added potential acts only
    # on that mode. Higher modes retain their positive bending stiffness.
    eigenvalue = 4.0 * wp.sin(3.14159265359 / 46.0) ** 2.0
    rate2 = kb / mass * eigenvalue * eigenvalue
    pulse = float(0.0)
    acoustic_energy = float(0.0)
    for step in range(64):
        q = float(0.0)
        for j in range(1, 23):
            shape = wp.sin(3.14159265359 * wp.float32(j) / 23.0)
            q = q + x[c, j][1] * shape / 11.5
        mean_accel = float(0.0)
        normal = float(0.0)
        for j in range(1, 23):
            center = x[c, j][1]
            left = x[c, j - 1][1]
            right = x[c, j + 1][1]
            ll = -x[c, 1][1]
            rr = -x[c, 22][1]
            if j > 1:
                ll = x[c, j - 2][1]
            if j < 22:
                rr = x[c, j + 2][1]
            fb = -kb * (ll - 4.0 * left + 6.0 * center - 4.0 * right + rr)
            shape = wp.sin(3.14159265359 * wp.float32(j) / 23.0)
            # Replace the fundamental quadratic bending potential by
            # U(q)=M*rate2*(q*q-w0*w0)^2/(8*w0*w0).
            # Its minima are +/-w0 and its small-oscillation rate is rate.
            snap = mass * shape * rate2 * q * (1.5 - 0.5 * q * q / (w0 * w0))
            gap = wp.max(length + center, 0.1 * length)
            drag = 1.81e-5 / length + 1.81e-5 * length * length / (gap * gap * gap)
            damping = 2.0 * p[c, 9] * p[c, 7] * mass + drag * dx
            force[c, j] = wp.vec2(0.0, fb + snap - damping * v[c, j][1])
        for j in range(1, 23):
            ay = force[c, j][1] / mass
            v[c, j] = v[c, j] + dt * force[c, j] / mass
            x[c, j] = x[c, j] + dt * v[c, j]
            mean_accel = mean_accel + ay / 22.0
            normal = normal + mass * ay
        pulse = wp.max(pulse, wp.abs(normal))
        volume_accel = WIDTH * length * mean_accel
        acoustic_energy = acoustic_energy + 1.225 / (4.0 * 3.14159265359 * 343.0) * volume_accel * volume_accel * dt
    traces[c, sample, 0] = 0.5 * (x[c, 11][1] + x[c, 12][1])
    traces[c, sample, 1] = pulse * WIDTH
    traces[c, sample, 2] = acoustic_energy


@wp.kernel
def predict_and_loss(theta: wp.array(dtype=wp.float32),
                     features: wp.array2d(dtype=wp.float32),
                     target: wp.array2d(dtype=wp.float32),
                     prediction: wp.array2d(dtype=wp.float32),
                     objective: wp.array(dtype=wp.float32)):
    c = wp.tid()
    length = features[c, 0]
    rigidity = features[c, 1]
    areal = features[c, 2]
    bend = features[c, 3]
    omega = features[c, 4]
    h = features[c, 5]
    loss_feature = features[c, 6]
    cf = wp.exp(theta[0])
    ca = wp.exp(theta[1])
    ct = wp.exp(theta[2])
    aw = theta[3]
    ah = theta[4]
    efficiency = wp.exp(theta[5])
    snap_loss = wp.exp(theta[6])
    prediction[c, 0] = cf / (length * length) * wp.sqrt(rigidity / (areal + ca * 1.225 * length))
    prediction[c, 1] = ct * length / bend * wp.exp(-aw * wp.log(omega * length / bend) - ah * wp.log(h / length))
    prediction[c, 2] = efficiency * wp.exp(-snap_loss * loss_feature)
    for k in range(3):
        residual = wp.log(prediction[c, k] / target[c, k])
        wp.atomic_add(objective, 0, residual * residual / 72.0)


def conditions():
    # Stratified log-space design; coprime permutations cover every range.
    u = (np.arange(CASES, dtype=np.float64) / (CASES - 1))
    ranges = [(6e-5, 1.2e-3), (2e7, 4e9), (320., 1400.), (.10, .35), (1.5, 12.)]
    result = np.empty((CASES, 11), dtype=np.float32)
    for k, (lo, hi) in enumerate(ranges):
        q = u[(np.arange(CASES) * [1, 5, 7, 11, 13][k]) % CASES]
        result[:, k] = lo * (hi / lo) ** q
    for index, row in enumerate(result):
        h, e, rho, length, _ = row[:5]
        d = e * h**3 / (12 * (1 - NU**2))
        m = rho * h + RHO_AIR * C_AIR_TRUE * length
        # Pinned straight-beam scale sets sampling only; measured frequency is FFT.
        rate = math.pi**2 / length**2 * math.sqrt(d / m)
        spacing = (16 * 2 * math.pi / rate) / SAMPLES
        dx = length / (N - 1)
        fastest = math.sqrt(16 * d / (m * dx**4) + 2 * rate**2)
        # Symplectic Euler stability bound, with margin for the snap potential.
        if spacing * fastest / SUBSTEPS >= 0.5:
            raise RuntimeError("Bending-chain timestep exceeds stability margin.")
        row[5:] = [d, m, rate, spacing / SUBSTEPS,
                   .03 + .03 * ((index * 17) % CASES) / (CASES - 1), SUBSTEPS]
    return result


def metrics(pred, target):
    relative = pred / target - 1
    return {name: {"relative_RMSE": float(np.sqrt(np.mean(relative[:, k]**2))),
                   "MAPE_percent": float(100 * np.mean(np.abs(relative[:, k])))}
            for k, name in enumerate(("f_flex", "tau_snap", "eta_snap"))}


def run(device):
    params = conditions()
    p = wp.array(params, dtype=wp.float32, device=device)
    arrays = [wp.zeros((CASES, N), dtype=wp.vec2, device=device) for _ in range(4)]
    traces = wp.zeros((CASES, SAMPLES, 3), dtype=wp.float32, device=device)
    wp.launch(initialize, CASES, inputs=[p, arrays[0], arrays[1]], device=device)
    for sample in range(SAMPLES):
        wp.launch(advance, CASES, inputs=[p, *arrays, traces, sample], device=device)
    data = traces.numpy().astype(np.float64)
    if not np.isfinite(data).all():
        raise RuntimeError("Non-finite simulation; calibration aborted.")
    targets, features, table = [], [], []
    for c, row in enumerate(params.astype(np.float64)):
        h, e, rho, length, omega, d, m, rate, dt, damping, substeps = row
        spacing = dt * int(substeps)
        y, force, radiation = data[c].T
        # Late release tail, Hann window, quadratic interpolation of FFT peak.
        tail = y[SAMPLES // 2:]
        if np.ptp(tail) <= 1e-6 * length:
            raise RuntimeError(f"Condition {c}: unresolved free-decay tail.")
        spectrum = np.abs(np.fft.rfft((tail - tail.mean()) * np.hanning(len(tail))))
        peak = int(np.argmax(spectrum[1:]) + 1)
        if peak <= 1 or peak >= len(spectrum) - 1:
            raise RuntimeError(f"Condition {c}: FFT peak is outside the resolved band.")
        offset = 0.
        if 1 <= peak < len(spectrum) - 1:
            a, b, cc = np.log(np.maximum(spectrum[peak-1:peak+2], 1e-30))
            if abs(a - 2*b + cc) > 1e-12:
                offset = float(np.clip(.5 * (a-cc)/(a-2*b+cc), -.5, .5))
        frequency = (peak + offset) / (len(tail) * spacing)
        crossings = np.flatnonzero((y[:-1] > 0) & (y[1:] <= 0)) + 1
        if not len(crossings):
            raise RuntimeError(f"Condition {c}: no snap-through; refusing fabricated reference.")
        crossing = int(crossings[0])
        lo, hi = max(0, crossing-12), min(SAMPLES, crossing+13)
        top = lo + int(np.argmax(force[lo:hi]))
        half = force[top] * .5
        left, right = top, top
        while left > 0 and force[left-1] >= half:
            left -= 1
        while right < SAMPLES-1 and force[right+1] >= half:
            right += 1
        tau = (right-left+1) * spacing
        # Initial curvature integral, same discrete operator as simulation.
        s = np.linspace(0, 1, N)
        initial = np.column_stack((length*s, .08*length*np.sin(np.pi*s)))
        curvature = np.diff(initial, n=2, axis=0) / (length/23)**2
        energy = .5 * d * WIDTH * (length/23) * np.sum(curvature**2)
        emitted = float(np.sum(radiation[lo:hi]))
        if energy <= 0 or emitted <= 0:
            raise RuntimeError(f"Condition {c}: non-positive calibration energy.")
        eta = emitted / energy
        # Dimensionless stiffness and viscous loss predictor, independent of eta.
        loss_feature = damping * (1 + math.sqrt(d/(e*h*length**2)))
        targets.append([frequency, tau, eta])
        features.append([length, d, rho*h, math.sqrt(e/rho), omega, h, loss_feature])
        table.append(dict(condition=c, h_m=h, E_Pa=e, rho_kg_m3=rho, L_m=length,
                          omega_rad_s=omega, D_N_m=d, dt_s=dt, substeps=int(substeps),
                          f_flex_sim_Hz=frequency, tau_snap_sim_s=tau, eta_snap_sim=eta,
                          snap_time_s=crossing*spacing, stored_bending_energy_J=float(energy),
                          radiated_energy_J=emitted, loss_feature=loss_feature,
                          pulse_width_resolution_s=spacing, damping_ratio=damping,
                          dimensionless=dict(h_over_L=h/length,
                                             omega_L_over_c_bend=omega*length/math.sqrt(e/rho),
                                             air_to_sheet_mass=RHO_AIR*C_AIR_TRUE*length/(rho*h)),
                          pulse_window_clipped=bool(left == 0 or right == SAMPLES-1)))
    target_np = np.asarray(targets, dtype=np.float32)
    f = wp.array(np.asarray(features, dtype=np.float32), dtype=wp.float32, device=device)
    t = wp.array(target_np, dtype=wp.float32, device=device)
    initial = np.array([math.log(1.57), math.log(.2), math.log(.5), .5, .5,
                        math.log(float(np.median(target_np[:, 2]))), math.log(1.)], dtype=np.float32)
    theta = wp.zeros(7, dtype=wp.float32, device=device, requires_grad=True)
    theta.assign(initial)
    prediction = wp.zeros((CASES, 3), dtype=wp.float32, device=device, requires_grad=True)
    objective = wp.zeros(1, dtype=wp.float32, device=device, requires_grad=True)
    def evaluate():
        objective.zero_()
        wp.launch(predict_and_loss, CASES, inputs=[theta, f, t, prediction, objective], device=device)
        return prediction.numpy().copy()
    before = evaluate()
    first = np.zeros(7)
    second = np.zeros(7)
    best_loss, best = float("inf"), initial.copy()
    for step in range(1, 401):
        objective.zero_()
        with wp.Tape() as tape:
            wp.launch(predict_and_loss, CASES, inputs=[theta, f, t, prediction, objective], device=device)
        value = float(objective.numpy()[0])
        if value < best_loss:
            best_loss, best = value, theta.numpy().copy()
        tape.backward(loss=objective)
        gradient = theta.grad.numpy().astype(np.float64)
        if not np.isfinite(gradient).all():
            raise RuntimeError("Non-finite Warp autodiff gradient.")
        first = .9*first + .1*gradient
        second = .999*second + .001*gradient**2
        updated = theta.numpy() - .025*(first/(1-.9**step))/(np.sqrt(second/(1-.999**step))+1e-8)
        theta.assign(updated.astype(np.float32))
        tape.zero()
    # Include the final Adam update when selecting the fitted parameters.
    evaluate()
    final_loss = float(objective.numpy()[0])
    if final_loss < best_loss:
        best_loss, best = final_loss, theta.numpy().copy()
    theta.assign(best)
    after = evaluate()
    if not np.isfinite(after).all() or not np.isfinite(best).all():
        raise RuntimeError("Non-finite fitted prediction or coefficient.")
    coefficients = dict(c_flex=float(np.exp(best[0])), c_air=float(np.exp(best[1])),
                        c_tau=float(np.exp(best[2])), alpha_w=float(best[3]), alpha_h=float(best[4]),
                        eta_snap_mean=float(np.exp(best[5])), c_snap_loss=float(np.exp(best[6])))
    return dict(device=str(device), warp_version=wp.__version__, conditions=table,
                coefficients=coefficients, relative_error_before=metrics(before, target_np),
                relative_error_after=metrics(after, target_np),
                fit=dict(method="Warp reverse-mode Tape + host Adam", steps=400,
                         objective="mean squared log relative residual", best_objective=best_loss,
                         eta_snap_sample_mean=float(target_np[:, 2].mean())),
                model=dict(nodes=N, samples=SAMPLES, substeps=SUBSTEPS, poisson_ratio=NU,
                           C_air_true=C_AIR_TRUE, L_eff="L", width_m=WIDTH,
                           initial_arch_height_over_L=0.08,
                           snap_potential="M*omega_1^2*(q^2-w0^2)^2/(8*w0^2)",
                           beta_snap=math.pi**4/4,
                           eta_definition="I_acoustic*c_sound/U_bend = E_radiated/U_bend in first crossing window; no clipping",
                           eta_fit="eta_snap_mean * exp(-c_snap_loss * loss_feature)",
                           loss_feature="zeta * (1 + sqrt(D/(E*h*L^2)))",
                           limitations=["1D pinned bending chain with modal double well; bounded imposed release kick",
                                        "no axial stretching springs; 64 fixed bending-stable substeps",
                                        "compact acoustic radiation proxy, no air field or acoustic back reaction",
                                        "phenomenological modal snap potential, not a resolved end-spring elastica",
                                        "release kick depends on omega/(omega+omega_1), limiting injected energy",
                                        "FFT of nonlinear decay tail; pulse width is sampled FWHM",
                                        "loss ratio stratified from 0.03 to 0.06; coefficients are design dependent",
                                        "training errors only; no held-out validation or wall-clock guarantee"]))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", help="Optional JSON destination; parent directory must exist")
    args = parser.parse_args()
    started = time.perf_counter()
    # Keep stdout parseable when Warp prints initialization/compilation messages.
    with contextlib.redirect_stdout(sys.stderr):
        wp.init()
        if wp.__version__ != "1.20.1":
            raise RuntimeError(f"Requires warp-lang==1.20.1; found {wp.__version__}")
        device = wp.get_device("cuda:0" if wp.is_cuda_available() else "cpu")
        result = run(device)
    result["elapsed_seconds"] = time.perf_counter() - started
    result["within_15_second_budget"] = result["elapsed_seconds"] <= 15
    summary = f"24 conditions; {device}; Warp {wp.__version__}; {result['elapsed_seconds']:.2f}s; 400 autodiff steps"
    result["summary"] = summary
    encoded = json.dumps(result, indent=2, ensure_ascii=False, allow_nan=False)
    if args.out:
        with open(args.out, "w", encoding="utf-8") as stream:
            stream.write(encoded + "\n")
    else:
        print(encoded)
    # JSON-only stdout without --out; summary is embedded and printed to stderr.
    print(summary, file=sys.stdout if args.out else sys.stderr)


if __name__ == "__main__":
    main()
