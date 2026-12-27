"""Offline development calibration tool only. Uses external NVIDIA Warp (Apache-2.0) outside PhysSE_Core runtime/distribution; zero runtime dependency in C# PhysSE.Core.

Requires numpy and warp-lang==1.20.1. Run with --out existing_directory/result.json, or omit --out for stdout.
A: staggered acoustic tube, resistive radiation and inertive aperture; wet wall
   uses a local potential-flow added-mass approximation and axial sin(pi*z/H).
B: phenomenological coupled van der Pol/cavity oscillators, St=0.20.
C: spherical outgoing nonlinear acoustics (Burgers flux, Rusanov dissipation),
   prescribed bipolar expansion pulse. Not reactive CFD or a strong-shock Euler
   solver: extreme energies are extrapolations of this reduced acoustic model.
Fits and reported errors are in-sample distillations, not experimental validation.
"""

import argparse
import contextlib
import json
import math
import sys

import numpy as np
import warp as wp


@wp.kernel
def tube(a: wp.array2d(dtype=float), p: wp.array2d(dtype=float),
         u: wp.array2d(dtype=float), trace: wp.array2d(dtype=float),
         wall: wp.array(dtype=float)):
    i = wp.tid()
    r = a[i, 0]
    height = a[i, 1]
    opening = a[i, 2]
    thickness = a[i, 3]
    phi = a[i, 4]
    length = height * (1.0 - phi)
    dx = length / 24.0
    dt = 0.4 * dx / 343.0
    ratio = opening * opening
    neck = thickness + 0.82 * r * opening
    # Aperture volume velocity / tube area; radiation resistance rho*c*(ka)^2/2.
    resistance = 1.225 * 343.0 * 0.015 / ratio
    inertance = 1.225 * neck / ratio
    for j in range(24):
        p[i, j] = wp.cos(1.5707963 * (float(j) + 0.5) / 24.0)
    for t in range(8192):
        for j in range(1, 24):
            u[i, j] = u[i, j] - dt / (1.225 * dx) * (p[i, j] - p[i, j - 1])
        u[i, 24] = (u[i, 24] + dt * p[i, 23] / inertance) / (1.0 + dt * resistance / inertance)
        for j in range(24):
            p[i, j] = p[i, j] - dt * 1.225 * 343.0 * 343.0 / dx * (u[i, j + 1] - u[i, j])
        trace[i, t] = p[i, 0]
    wet = float(0.0)
    total = float(0.0)
    for j in range(256):
        z = (float(j) + 0.5) / 256.0
        shape = wp.sin(3.141592654 * z)
        total = total + shape * shape
        if z < phi:
            # Radial fluid penetration for axial wavenumber pi/H.
            wet = wet + shape * shape / wp.sqrt(1.0 + (3.141592654 * r / height) ** 2.0)
    wall[i] = 1.0 / wp.sqrt(1.0 + 1000.0 * r / (7800.0 * thickness) * wet / total)


@wp.kernel
def airflow(a: wp.array2d(dtype=float), out: wp.array2d(dtype=float)):
    i = wp.tid()
    speed = a[i, 0]
    diameter = a[i, 1]
    fc = a[i, 2]
    ws = 6.283185307 * 0.2 * speed / diameter
    wc = 6.283185307 * fc
    dt = 0.025 / wp.max(ws, wc)
    x = float(0.1)
    v = float(0.0)
    y = float(0.0)
    w = float(0.0)
    base = float(0.1)
    vb = float(0.0)
    energy = float(0.0)
    reference = float(0.0)
    count = wp.min(131072, wp.max(32768, int(240.0 * wp.max(ws, wc) / (0.025 * wp.min(ws, wc)))))
    for t in range(count):
        v = v + dt * (0.22 * ws * (1.0 - x*x) * v - ws*ws*x + 0.08*ws*ws*y)
        w = w + dt * (-0.12*wc*w - wc*wc*y + 0.12*wc*wc*x)
        vb = vb + dt * (0.22*ws*(1.0-base*base)*vb - ws*ws*base)
        x = x + dt*v
        y = y + dt*w
        base = base + dt*vb
        if t >= count // 2:
            energy = energy + (x + y)*(x + y) / float(count - count // 2)
            reference = reference + base*base / float(count - count // 2)
    out[i, 0] = wp.sqrt(energy / reference)
    out[i, 1] = 0.5 * 1.225 * speed*speed * wp.sqrt(energy)


@wp.func
def flux(p: float):
    return 343.0*p + 0.5*1.2*p*p/(1.225*343.0)


@wp.kernel
def spherical(a: wp.array2d(dtype=float), old: wp.array2d(dtype=float),
              new: wp.array2d(dtype=float), trace: wp.array2d(dtype=float), step: int):
    index = wp.tid()
    i = index // old.shape[1]
    j = index % old.shape[1]
    radius = a[i, 0]
    dx = a[i, 3]
    dt = a[i, 4]
    tau = a[i, 5]
    amplitude = a[i, 6]
    center = old[i, j]
    left = float(0.0)
    right = float(0.0)
    if j > 0:
        left = old[i, j - 1]
    else:
        phase = (float(step) + 0.5) * dt / tau
        if phase < 2.0:
            left = amplitude * wp.sin(3.141592654 * phase)
    if j < 127:
        right = old[i, j + 1]
    else:
        right = center
    sl = wp.max(wp.abs(343.0 + 1.2*left/(1.225*343.0)), wp.abs(343.0 + 1.2*center/(1.225*343.0)))
    sr = wp.max(wp.abs(343.0 + 1.2*right/(1.225*343.0)), wp.abs(343.0 + 1.2*center/(1.225*343.0)))
    fl = 0.5*(flux(left) + flux(center) - sl*(center-left))
    fr = 0.5*(flux(center) + flux(right) - sr*(right-center))
    new[i, j] = (center - dt/dx*(fr-fl)) / (1.0 + dt*343.0/(radius+(float(j)+0.5)*dx))
    if j == 96:
        trace[i, step] = new[i, j]


@wp.kernel
def predict(theta: wp.array(dtype=float), a: wp.array2d(dtype=float),
            target: wp.array2d(dtype=float), out: wp.array2d(dtype=float),
            loss: wp.array(dtype=float), mode: int):
    i = wp.tid()
    b0 = float(0.0)
    b1 = float(0.0)
    if mode == 0:
        r = a[i, 0]
        h = a[i, 1]
        q = a[i, 2]
        wall = a[i, 3]
        phi = a[i, 4]
        air = h*(1.0-phi)
        fq = 343.0 / (4.0*(air+wp.exp(theta[0])*r*q))
        fh = 343.0/6.283185307 * wp.sqrt(q*q/(air*(wall+wp.exp(theta[1])*r*q)))
        power = wp.exp(theta[2])
        # Log-sum-exp avoids overflow in negative powers of Hz.
        z = wp.min(wp.log(fq), wp.log(fh))
        b0 = wp.exp(z - wp.log(wp.exp(-power*(wp.log(fq)-z))+wp.exp(-power*(wp.log(fh)-z)))/power)
        b1 = 1.0/wp.sqrt(1.0+wp.exp(theta[3])*1000.0*r/(7800.0*wall)*wp.pow(phi, wp.exp(theta[4])))
    elif mode == 1:
        delta = (0.2*a[i, 0]/a[i, 1]-a[i, 2])/a[i, 2]
        b0 = 1.0+wp.exp(theta[0])*wp.exp(-wp.pow(delta/wp.exp(theta[1]), 2.0))
        b1 = wp.exp(theta[3]+theta[2]*wp.log(a[i, 0]))
    else:
        r = a[i, 0]
        energy = a[i, 1]
        velocity = a[i, 2]
        b0 = wp.exp(theta[0]+theta[1]*wp.log(r/343.0)+theta[2]*wp.log(energy/(101325.0*r*r*r))+theta[3]*wp.log(343.0/velocity))
        b1 = wp.exp(theta[6]+theta[4]*wp.log(energy/(r*r*r))+theta[5]*wp.log(velocity/343.0))
    out[i, 0] = b0
    out[i, 1] = b1
    wp.atomic_add(loss, 0, (wp.pow(wp.log(b0/target[i, 0]), 2.0)+wp.pow(wp.log(b1/target[i, 1]), 2.0))/float(2*a.shape[0]))


def design(n, ranges):
    return np.array([np.geomspace(lo, hi, n)[(np.arange(n)*k) % n]
                     for (lo, hi), k in zip(ranges, (1, 5, 7, 11, 13))], dtype=np.float32).T.copy()


def fit(device, mode, data, target, initial, names, outputs):
    if not np.isfinite(target).all() or np.any(target <= 0):
        raise RuntimeError(f"Experiment {mode}: invalid measured targets")
    a, t = [wp.array(x, dtype=float, device=device) for x in (data, target.astype(np.float32))]
    theta = wp.array(np.array(initial, np.float32), dtype=float, device=device, requires_grad=True)
    out = wp.zeros(target.shape, dtype=float, device=device, requires_grad=True)
    loss = wp.zeros(1, dtype=float, device=device, requires_grad=True)
    def evaluate():
        loss.zero_()
        wp.launch(predict, len(data), inputs=[theta, a, t, out, loss, mode], device=device)
        return out.numpy().copy()
    before = evaluate()
    m, v, best, score = np.zeros(len(initial)), np.zeros(len(initial)), theta.numpy(), math.inf
    for step in range(1, 601):
        loss.zero_()
        with wp.Tape() as tape:
            wp.launch(predict, len(data), inputs=[theta, a, t, out, loss, mode], device=device)
        value = float(loss.numpy()[0])
        if value < score:
            score, best = value, theta.numpy().copy()
        tape.backward(loss=loss)
        g = theta.grad.numpy().astype(float)
        if not np.isfinite(g).all():
            raise RuntimeError("Non-finite autodiff gradient")
        m, v = .9*m+.1*g, .999*v+.001*g*g
        theta.assign((theta.numpy()-.025*(m/(1-.9**step))/(np.sqrt(v/(1-.999**step))+1e-8)).astype(np.float32))
        tape.zero()
    theta.assign(best)
    after = evaluate()
    positive = {0: (0, 1, 2, 3, 4), 1: (0, 1, 3), 2: (0, 6)}[mode]
    coefficients = {name: float(np.exp(best[k]) if k in positive else best[k]) for k, name in enumerate(names)}
    def metrics(pred):
        return {name: dict(MAPE_percent=float(100*np.mean(np.abs(pred[:, k]/target[:, k]-1))),
                           RMSE=float(np.sqrt(np.mean((pred[:, k]-target[:, k])**2)))) for k, name in enumerate(outputs)}
    return dict(coefficients=coefficients, before=metrics(before), after=metrics(after),
                conditions=data.tolist(), measured=target.tolist(), predictions=after.tolist(),
                objective=score, steps=600)


def run(device):
    def array(x):
        return wp.array(x, dtype=float, device=device)
    def zeros(shape):
        return wp.zeros(shape, dtype=float, device=device)
    a = design(18, [(.025, .14), (.08, .32), (.30, 1), (.001, .004), (.05, .85)])
    trace, wall = zeros((18, 8192)), zeros(18)
    wp.launch(tube, 18, inputs=[array(a), zeros((18, 24)), zeros((18, 25)), trace, wall], device=device)
    measured = trace.numpy().astype(float)
    frequencies = []
    for i, (row, signal) in enumerate(zip(a, measured)):
        dt = .4*row[1]*(1-row[4])/24/343
        if not np.isfinite(signal).all() or not np.isfinite(dt) or dt <= 0:
            raise RuntimeError(f"A condition {i}: invalid FFT input")
        spectrum = np.abs(np.fft.rfft((signal-signal.mean())*np.hanning(len(signal)), n=32768))
        if not np.isfinite(spectrum).all() or not np.any(spectrum[1:] > 0):
            raise RuntimeError(f"A condition {i}: unresolved frequency peak")
        length = row[1]*(1-row[4])
        max_frequency = 0.65 * 343.0 / (2.0 * length)
        bins = np.fft.rfftfreq(32768, d=dt)
        candidates = np.flatnonzero((bins > 0) & (bins <= max_frequency))
        if not len(candidates) or not np.any(spectrum[candidates] > 0):
            raise RuntimeError(f"A condition {i}: unresolved fundamental peak")
        peak = candidates[np.argmax(spectrum[candidates])]
        left, center, right = spectrum[peak-1:peak+2]
        curvature = left - 2.0*center + right
        offset = np.clip(0.5*(left-right)/curvature, -0.5, 0.5) if curvature < 0 else 0.0
        frequencies.append(min((peak+offset)/(32768*dt), max_frequency))
    results = {"A": fit(device, 0, a, np.column_stack((frequencies, wall.numpy())),
                        np.log([.6, .6, 2., .7, 1.]),
                        ["k_end", "k_neck", "p", "c_add", "gamma"], ["f_cav_Hz", "f_wall_ratio"])}
    b = design(16, [(3, 35), (.008, .10), (140, 1100)])
    measured_b = zeros((16, 2))
    wp.launch(airflow, 16, inputs=[array(b), measured_b], device=device)
    results["B"] = fit(device, 1, b, measured_b.numpy(), [0., math.log(.2), 2., math.log(.6)],
                        ["c_lock", "sigma_lock", "beta_u", "p_rms_scale"], ["lockin_gain", "p_rms_Pa"])
    c = design(16, [(.02, .25), (2, 4000), (10, 120)])
    radius, energy, speed = c.T.astype(float)
    tau = radius/speed
    dx = np.maximum(2., 12*radius)/128
    amplitude = np.sqrt(energy*1.225*343/(4*np.pi*radius**2*tau))
    dt = .35*dx/(343+1.2*amplitude/(1.225*343))
    steps = int(np.ceil(np.max((128*dx/343+12*tau)/dt)))
    params = array(np.column_stack((c, dx, dt, tau, amplitude)).astype(np.float32))
    old, new, trace_c = zeros((16, 128)), zeros((16, 128)), zeros((16, steps))
    for step in range(steps):
        wp.launch(spherical, 16 * 128, inputs=[params, old, new, trace_c, step], device=device)
        old, new = new, old
    targets = []
    for i, signal in enumerate(trace_c.numpy().astype(float)):
        if not np.isfinite(signal).all() or not np.isfinite(dt[i]) or dt[i] <= 0:
            raise RuntimeError(f"C condition {i}: invalid positive-phase input")
        peak = int(np.argmax(signal))
        crossings = np.flatnonzero(signal[peak+1:] <= 0)
        if signal[peak] <= 0 or not len(crossings):
            raise RuntimeError(f"C condition {i}: unresolved positive phase")
        # Positive phase starts at first 1% peak arrival; interpolate zero end.
        start = np.flatnonzero(signal[:peak+1] >= .01*signal[peak])[0]
        end = peak+1+int(crossings[0])
        denominator = signal[end-1] - signal[end]
        if denominator <= 0:
            raise RuntimeError(f"C condition {i}: invalid zero crossing")
        end_time = end-1+signal[end-1]/denominator
        if end_time <= start:
            raise RuntimeError(f"C condition {i}: invalid positive-phase duration")
        # Undo spherical 1/r spreading to report peak pressure at the surface R0.
        r_obs = radius[i] + 96.5*dx[i]
        p_ref = signal[peak] * (r_obs / radius[i])
        targets.append([(end_time-start)*dt[i], p_ref])
    results["C"] = fit(device, 2, c, np.array(targets), [0., 1., 0., 1., .5, .5, 0.],
                        ["c_tplus", "alpha_r", "alpha_e", "alpha_v", "beta_e", "beta_v", "p_peak_scale"],
                        ["t_plus_s", "p_peak_surface_Pa"])
    return dict(device=str(device), warp_version=wp.__version__, experiments=results,
                metadata=dict(method="Warp Tape reverse AD; Adam; squared log residual",
                              fields_A=["R_m", "H_m", "r_open_over_R", "h_w_m", "phi"],
                              fields_B=["U_m_s", "D_m", "f_cav_Hz"], fields_C=["R0_m", "E_J", "v_exp_m_s"],
                              C_cells=128, C_steps=steps, C_observer_radius_m=(radius+96.5*dx).tolist(),
                              C_dt_s=dt.tolist(), C_positive_phase="1% peak arrival to first post-peak zero",
                              limitations=__doc__, validation="training conditions only"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", help="JSON path; parent must already exist; default: stdout")
    args = parser.parse_args()
    with contextlib.redirect_stdout(sys.stderr):
        wp.init()
        if wp.__version__ != "1.20.1":
            raise RuntimeError("Requires warp-lang==1.20.1")
        result = run(wp.get_device("cuda:0" if wp.is_cuda_available() else "cpu"))
    if args.out:
        with open(args.out, "w", encoding="utf-8") as stream:
            json.dump(result, stream, indent=2, ensure_ascii=False, allow_nan=False)
            stream.write("\n")
    else:
        json.dump(result, sys.stdout, indent=2, ensure_ascii=False, allow_nan=False)
        sys.stdout.write("\n")
    print(f"{result['device']}; Warp {result['warp_version']}; A/B/C: 18/16/16 conditions", file=sys.stderr)
    for name, experiment in result["experiments"].items():
        print(name + ": " + "; ".join(f"{key} MAPE {experiment['before'][key]['MAPE_percent']:.1f}% -> {value['MAPE_percent']:.1f}%" for key, value in experiment["after"].items()), file=sys.stderr)


if __name__ == "__main__":
    main()
