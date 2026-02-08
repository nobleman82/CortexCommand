window.cncVisualizer = {
    scene: null,
    camera: null,
    renderer: null,
    controls: null,
    toolGroup: null,
    gcodeLayer: new THREE.Group(),
    voxels: null,
    voxelSize: 0.5,
    simSpeedMultiplier: 1,
    isSimulating: false,
    workpieceSize: { x: 150, y: 100, z: 4 },
    points: [],
    lastPos: new THREE.Vector3(0, 0, 10) // Speicher für Interpolation
};

// ZENTRALE FUNKTION: Simulation zurücksetzen
window.resetSimulation = function () {
    const v = window.cncVisualizer;
    v.isSimulating = false;

    if (v.toolGroup) {
        v.toolGroup.position.set(0, 0, 10);
        v.lastPos.set(0, 0, 10);
    }

    if (v.voxels) {
        v.scene.remove(v.voxels);
        v.voxels.geometry.dispose();
        v.voxels.material.dispose();
        v.voxels = null;
    }

    createWorkpiece();
};

window.updateWorkpieceSettings = function (width, height, thickness) {
    const v = window.cncVisualizer;
    v.workpieceSize = {
        x: parseFloat(width),
        y: parseFloat(height),
        z: parseFloat(thickness)
    };
    window.resetSimulation();
};

window.initCncVisualizer = function (containerId) {
    const container = document.getElementById(containerId);
    if (!container) return;
    const v = window.cncVisualizer;

    v.scene = new THREE.Scene();
    v.scene.background = new THREE.Color(0x020617);

    v.camera = new THREE.PerspectiveCamera(45, container.clientWidth / container.clientHeight, 1, 5000);
    v.camera.position.set(200, -250, 200);
    v.camera.up.set(0, 0, 1);

    v.renderer = new THREE.WebGLRenderer({ antialias: true, powerPreference: "high-performance" });
    v.renderer.setSize(container.clientWidth, container.clientHeight);
    v.renderer.setPixelRatio(window.devicePixelRatio);
    container.appendChild(v.renderer.domElement);

    const resizeObserver = new ResizeObserver(() => {
        if (!container.clientWidth) return;
        v.camera.aspect = container.clientWidth / container.clientHeight;
        v.camera.updateProjectionMatrix();
        v.renderer.setSize(container.clientWidth, container.clientHeight);
    });
    resizeObserver.observe(container);

    if (typeof THREE.OrbitControls !== 'undefined') {
        v.controls = new THREE.OrbitControls(v.camera, v.renderer.domElement);
    }

    v.scene.add(new THREE.AmbientLight(0xffffff, 0.7));
    const sun = new THREE.DirectionalLight(0xffffff, 0.8);
    sun.position.set(100, -100, 200);
    v.scene.add(sun);

    const createAxisLabel = (text, pos, color) => {
        const canvas = document.createElement('canvas');
        canvas.width = 128; canvas.height = 128;
        const ctx = canvas.getContext('2d');
        ctx.fillStyle = color;
        ctx.font = 'bold 80px Arial';
        ctx.textAlign = 'center';
        ctx.fillText(text, 64, 80);
        const tex = new THREE.CanvasTexture(canvas);
        const sprite = new THREE.Sprite(new THREE.SpriteMaterial({ map: tex }));
        sprite.position.copy(pos);
        sprite.scale.set(15, 15, 1);
        v.scene.add(sprite);
    };
    createAxisLabel('X', new THREE.Vector3(160, 0, 5), '#ef4444');
    createAxisLabel('Y', new THREE.Vector3(0, 110, 5), '#22c55e');

    createWorkpiece();

    v.toolGroup = new THREE.Group();
    const spindle = new THREE.Mesh(new THREE.CylinderGeometry(6, 6, 30, 16), new THREE.MeshStandardMaterial({ color: 0x94a3b8 }));
    spindle.rotation.x = Math.PI / 2;
    spindle.position.z = 25;

    const bit = new THREE.Mesh(new THREE.CylinderGeometry(1.5, 1.5, 10, 16), new THREE.MeshStandardMaterial({ color: 0xeab308 }));
    bit.rotation.x = Math.PI / 2;
    bit.position.z = 5;

    v.toolGroup.add(spindle);
    v.toolGroup.add(bit);
    v.scene.add(v.toolGroup);
    v.scene.add(v.gcodeLayer);

    function animate() {
        requestAnimationFrame(animate);
        if (v.controls) v.controls.update();
        v.renderer.render(v.scene, v.camera);
    }
    animate();
};

function createWorkpiece() {
    const v = window.cncVisualizer;
    const nx = Math.floor(v.workpieceSize.x / v.voxelSize);
    const ny = Math.floor(v.workpieceSize.y / v.voxelSize);
    const nz = Math.floor(v.workpieceSize.z / v.voxelSize);

    const geo = new THREE.BoxGeometry(v.voxelSize, v.voxelSize, v.voxelSize);
    const mat = new THREE.MeshPhongMaterial({ color: 0x475569 });
    v.voxels = new THREE.InstancedMesh(geo, mat, nx * ny * nz);

    let idx = 0;
    const dummy = new THREE.Object3D();
    for (let x = 0; x < nx; x++) {
        for (let y = 0; y < ny; y++) {
            for (let z = 0; z < nz; z++) {
                dummy.position.set(
                    x * v.voxelSize,
                    y * v.voxelSize,
                    (z * v.voxelSize - v.workpieceSize.z) + v.voxelSize
                );
                dummy.updateMatrix();
                v.voxels.setMatrixAt(idx++, dummy.matrix);
            }
        }
    }
    v.scene.add(v.voxels);
}

// Hilfsfunktion: Distanz Punkt zu Linie für saubere Schnitte
function getSqDistPointToSegment(p, a, b) {
    const l2 = a.distanceToSquared(b);
    if (l2 === 0) return p.distanceToSquared(a);
    let t = ((p.x - a.x) * (b.x - a.x) + (p.y - a.y) * (b.y - a.y)) / l2;
    t = Math.max(0, Math.min(1, t));
    return p.distanceToSquared(new THREE.Vector2(
        a.x + t * (b.x - a.x),
        a.y + t * (b.y - a.y)
    ));
}

function performCut(start, end) {
    const v = window.cncVisualizer;
    if (!v.voxels) return;

    const mat = new THREE.Matrix4();
    const dummy = new THREE.Object3D();
    const radiusSq = 2.25; // 1.5mm Radius im Quadrat

    let needsUpdate = false;

    // Bounding Box der Bewegung für Performance
    const minX = Math.min(start.x, end.x) - 3;
    const maxX = Math.max(start.x, end.x) + 3;
    const minY = Math.min(start.y, end.y) - 3;
    const maxY = Math.max(start.y, end.y) + 3;

    for (let i = 0; i < v.voxels.count; i++) {
        v.voxels.getMatrixAt(i, mat);
        const vx = mat.elements[12];
        const vy = mat.elements[13];
        const vz = mat.elements[14];

        if (vx < minX || vx > maxX || vy < minY || vy > maxY) continue;

        const distSq = getSqDistPointToSegment(
            new THREE.Vector2(vx, vy),
            new THREE.Vector2(start.x, start.y),
            new THREE.Vector2(end.x, end.y)
        );

        if (distSq < radiusSq) {
            const currentZ = Math.min(start.z, end.z);
            if (vz > (currentZ - 0.1)) {
                dummy.scale.set(0, 0, 0);
                dummy.position.set(vx, vy, vz);
                dummy.updateMatrix();
                v.voxels.setMatrixAt(i, dummy.matrix);
                needsUpdate = true;
            }
        }
    }
    if (needsUpdate) v.voxels.instanceMatrix.needsUpdate = true;
}

window.updateToolPosition = function (x, y, z) {
    const v = window.cncVisualizer;
    if (v && v.toolGroup) {
        const newPos = new THREE.Vector3(x, y, z);

        if (!v.isSimulating) {
            // Schneide den Pfad von der letzten zur neuen Position
            performCut(v.lastPos, newPos);
        }

        v.toolGroup.position.copy(newPos);
        v.lastPos.copy(newPos);
    }
};

window.renderGCode = function (gcodeText) {
    const v = window.cncVisualizer;
    while (v.gcodeLayer.children.length > 0) { v.gcodeLayer.remove(v.gcodeLayer.children[0]); }
    v.points = [];

    let curX = 0, curY = 0, curZ = 0, curF = 1200;
    let lastMode = 'G0';
    const lines = gcodeText.split('\n');

    lines.forEach(line => {
        const l = line.toUpperCase().trim();
        if (!l || l.startsWith('(') || l.startsWith('%')) return;

        if (l.includes('G00') || l.includes('G0 ')) lastMode = 'G0';
        if (l.includes('G01') || l.includes('G1 ')) lastMode = 'G1';

        const oldPos = new THREE.Vector3(curX, curY, curZ);
        const xM = /X([-+]?[0-9]*\.?[0-9]+)/.exec(l);
        const yM = /Y([-+]?[0-9]*\.?[0-9]+)/.exec(l);
        const zM = /Z([-+]?[0-9]*\.?[0-9]+)/.exec(l);
        const fM = /F([-+]?[0-9]*\.?[0-9]+)/.exec(l);

        if (fM) curF = parseFloat(fM[1]);
        if (xM) curX = parseFloat(xM[1]);
        if (yM) curY = parseFloat(yM[1]);
        if (zM) curZ = parseFloat(zM[1]);

        const newPos = new THREE.Vector3(curX, curY, curZ);

        if (xM || yM || zM) {
            const isG0 = (lastMode === 'G0');
            v.points.push({ pos: newPos.clone(), feed: isG0 ? 5000 : curF, isG0: isG0 });
            const mat = new THREE.LineBasicMaterial({ color: isG0 ? 0xff4444 : 0x00ff00 });
            const geom = new THREE.BufferGeometry().setFromPoints([oldPos, newPos]);
            v.gcodeLayer.add(new THREE.Line(geom, mat));
        }
    });
};

window.startSimulation = function () {
    const v = window.cncVisualizer;
    if (v.isSimulating || v.points.length === 0) return;
    v.isSimulating = true;
    let idx = 0;
    let lastTime = performance.now();

    const step = (now) => {
        if (!v.isSimulating || idx >= v.points.length) { v.isSimulating = false; return; }
        const dt = (now - lastTime) / 1000;
        lastTime = now;

        const p = v.points[idx];
        const startPos = v.toolGroup.position.clone();
        const dist = startPos.distanceTo(p.pos);

        if (dist > 0.1) {
            const move = Math.min(dist, (p.feed / 60) * dt * v.simSpeedMultiplier);
            const nextPos = startPos.clone().add(new THREE.Vector3().subVectors(p.pos, startPos).normalize().multiplyScalar(move));

            v.toolGroup.position.copy(nextPos);
            if (!p.isG0) performCut(startPos, nextPos);
            v.lastPos.copy(nextPos);
        } else {
            idx++;
        }
        requestAnimationFrame(step);
    };
    requestAnimationFrame(step);
};

window.setSimSpeed = function (speed) {
    window.cncVisualizer.simSpeedMultiplier = parseFloat(speed);
};

window.toggleMaterialTransparency = function (isTransparent) {
    const v = window.cncVisualizer;
    if (v.voxels && v.voxels.material) {
        v.voxels.material.transparent = isTransparent;
        v.voxels.material.opacity = isTransparent ? 0.3 : 1.0;
        v.voxels.material.needsUpdate = true;
    }
};