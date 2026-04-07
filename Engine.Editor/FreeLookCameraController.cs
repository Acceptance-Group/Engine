using System;
using Engine.Core;
using Engine.Graphics;
using Engine.Math;

namespace Engine.Editor;

public sealed class FreeLookCameraController
{
    private readonly Camera _camera;
    private float _yaw = -90.0f;
    private float _pitch;
    private float _movementSpeed = 5.0f;
    private float _rotationSensitivity = 0.1f;
    private float _zoomSensitivity = 0.3f;
    private float _speedScrollSensitivity = 2.0f;
    private bool _firstMouse = true;
    private bool _mouseCaptured;

    public float MovementSpeed
    {
        get => _movementSpeed;
        set => _movementSpeed = MathF.Max(0.1f, value);
    }

    public float RotationSensitivity
    {
        get => _rotationSensitivity;
        set => _rotationSensitivity = MathF.Max(0.01f, value);
    }

    public bool IsCapturing => _mouseCaptured;

    public FreeLookCameraController(Camera camera)
    {
        _camera = camera ?? throw new ArgumentNullException(nameof(camera));
    }

    private const int RightMouseButton = 1;

    public void Update(float deltaTime, bool canCaptureMouse = true)
    {
        if (!canCaptureMouse && !_mouseCaptured)
            return;

        bool rightMouseHeld = Input.GetMouseButton(RightMouseButton);

        if (!_mouseCaptured && canCaptureMouse && rightMouseHeld)
        {
            SyncFromCamera();
            _mouseCaptured = true;
            _firstMouse = true;
            Input.OverrideMousePosition(Input.MousePosition);
        }

        if (_mouseCaptured && !rightMouseHeld)
        {
            _mouseCaptured = false;
        }

        if (_mouseCaptured)
        {
            ApplyScrollSpeed();
            ProcessMouseMovement();
            ProcessKeyboardInput(deltaTime);
        }
    }

    public void SyncFromCamera()
    {
        Vector3 forward = _camera.Forward;
        forward = forward.Normalized();

        float pitchRad = MathF.Asin(System.Math.Clamp(forward.Y, -1.0f, 1.0f));
        float yawRad = MathF.Atan2(-forward.X, -forward.Z);

        _yaw = yawRad * (180.0f / MathF.PI);
        _pitch = pitchRad * (180.0f / MathF.PI);

        if (_pitch > 89.0f)
            _pitch = 89.0f;
        if (_pitch < -89.0f)
            _pitch = -89.0f;
    }

    private void ProcessMouseMovement()
    {
        var mouseDelta = Input.MouseDelta;

        if (_firstMouse)
        {
            _firstMouse = false;
            return;
        }

        bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);

        float xOffset = mouseDelta.X * _rotationSensitivity;
        float yOffset = mouseDelta.Y * _rotationSensitivity;

        if (altHeld)
        {
            AdjustFieldOfView(yOffset);
            return;
        }

        _yaw -= xOffset;
        _pitch += yOffset;

        if (_pitch > 89.0f)
            _pitch = 89.0f;
        if (_pitch < -89.0f)
            _pitch = -89.0f;

        float yawRad = _yaw * MathF.PI / 180.0f;
        float pitchRad = _pitch * MathF.PI / 180.0f;

        Quaternion yawRotation = Quaternion.FromAxisAngle(Vector3.Up, yawRad);
        Quaternion pitchRotation = Quaternion.FromAxisAngle(Vector3.Right, pitchRad);
        _camera.Rotation = yawRotation * pitchRotation;
    }

    private void AdjustFieldOfView(float mouseYOffset)
    {
        float fovDegrees = _camera.FOV * (180f / MathF.PI);
        fovDegrees -= mouseYOffset * _zoomSensitivity;
        fovDegrees = System.Math.Clamp(fovDegrees, 25f, 120f);
        _camera.FOV = fovDegrees * (MathF.PI / 180f);
    }

    private void ProcessKeyboardInput(float deltaTime)
    {
        bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        float speedMultiplier = shiftHeld ? 2.0f : 1.0f;
        float velocity = _movementSpeed * speedMultiplier * deltaTime;

        Vector3 position = _camera.Position;
        Vector3 forward = _camera.Forward;
        Vector3 right = _camera.Right;
        Vector3 up = _camera.Up;

        if (Input.GetKey(KeyCode.W))
            position += forward * velocity;
        if (Input.GetKey(KeyCode.S))
            position -= forward * velocity;
        if (Input.GetKey(KeyCode.A))
            position -= right * velocity;
        if (Input.GetKey(KeyCode.D))
            position += right * velocity;
        if (Input.GetKey(KeyCode.Q))
            position -= up * velocity;
        if (Input.GetKey(KeyCode.E))
            position += up * velocity;

        _camera.Position = position;
    }

    private void ApplyScrollSpeed()
    {
        float scroll = Input.ScrollDelta;
        if (MathF.Abs(scroll) < 0.0001f)
            return;

        _movementSpeed += scroll * _speedScrollSensitivity;
        _movementSpeed = System.Math.Clamp(_movementSpeed, 0.5f, 100f);
    }
}
