using UnityEngine;

namespace CampusCommons.TeamShop
{
    /// <summary>
    /// Lightweight, shop-only cosmetics. No Level/XP/VFX components are touched.
    /// All sprites are created at runtime, so no external particle asset is required.
    /// Existing shop IDs remain unchanged to preserve previous local test grants.
    /// </summary>
    public sealed class StyleShopEffects
    {
        // LibraryAvatarPreview renders only layer 2 (Ignore Raycast).
        // SHOP effect sprites must use the same layer as the avatar meshes
        // to appear in the MY CHARACTER inventory preview camera.
        private const int AvatarPreviewLayer = 2;
        private readonly Transform model;
        private readonly Transform root;
        private readonly Transform footprintRoot;
        private readonly GameObject starGroup, heartGroup, footprintGroup, bubbleGroup;
        private readonly SpriteRenderer[] stars = new SpriteRenderer[6];
        private readonly SpriteRenderer[] hearts = new SpriteRenderer[4];
        private readonly SpriteRenderer[] bubbles = new SpriteRenderer[5];
        private readonly SpriteRenderer[] footprints = new SpriteRenderer[10];
        private readonly float[] footprintBorn = new float[10];
        private readonly Sprite[] generatedSprites = new Sprite[4];
        private readonly Texture2D[] generatedTextures = new Texture2D[4];
        private Vector3 lastStepPosition;
        private int nextFootprint;
        private bool hasStepPosition;
        private bool disposed;

        public StyleShopEffects(Transform avatarModel)
        {
            model = avatarModel;
            var host = new GameObject("CC Style Shop FX");
            host.layer = AvatarPreviewLayer;
            root = host.transform;
            root.SetParent(model, false);

            // Do not parent footprints to the moving player: steps must remain on the floor.
            footprintRoot = new GameObject("CC Style Shop Footprints").transform;
            footprintRoot.gameObject.layer = AvatarPreviewLayer;

            generatedSprites[0] = MakeSprite(0);
            generatedSprites[1] = MakeSprite(1);
            generatedSprites[2] = MakeSprite(2);
            generatedSprites[3] = MakeSprite(3);

            starGroup = NewChild(root, "01 - Small stars");
            heartGroup = NewChild(root, "02 - Hearts and twinkles");
            footprintGroup = NewChild(footprintRoot, "03 - Glowing footprints");
            bubbleGroup = NewChild(root, "04 - Soap bubbles");

            for (int i = 0; i < stars.Length; i++)
                stars[i] = NewSprite(starGroup.transform, "Star " + i,
                    generatedSprites[0], new Color(1f, .87f, .47f), .13f);
            for (int i = 0; i < hearts.Length; i++)
                hearts[i] = NewSprite(heartGroup.transform, "Heart " + i,
                    i == 3 ? generatedSprites[0] : generatedSprites[1],
                    i == 3 ? new Color(1f, .89f, .94f) : new Color(1f, .50f, .70f), .14f);
            for (int i = 0; i < bubbles.Length; i++)
                bubbles[i] = NewSprite(bubbleGroup.transform, "Bubble " + i,
                    generatedSprites[3], new Color(.72f, .93f, 1f), .18f);
            for (int i = 0; i < footprints.Length; i++)
            {
                footprints[i] = NewSprite(footprintGroup.transform, "Footprint " + i,
                    generatedSprites[2], new Color(.65f, .69f, 1f, 0f), .19f);
                footprints[i].gameObject.SetActive(false);
            }
            starGroup.SetActive(false);
            heartGroup.SetActive(false);
            footprintGroup.SetActive(false);
            bubbleGroup.SetActive(false);
        }

        public bool IsValid => !disposed && model && root;

        // Parameter order intentionally matches the original StyleShopRuntime.Apply call.
        public void Apply(bool starOn, bool heartOn, bool footprintsOn, bool bubblesOn)
        {
            if (!IsValid) return;
            if (starGroup.activeSelf != starOn) starGroup.SetActive(starOn);
            if (heartGroup.activeSelf != heartOn) heartGroup.SetActive(heartOn);
            if (bubbleGroup.activeSelf != bubblesOn) bubbleGroup.SetActive(bubblesOn);
            if (footprintGroup.activeSelf != footprintsOn)
            {
                footprintGroup.SetActive(footprintsOn);
                hasStepPosition = false;
                for (int i = 0; i < footprints.Length; i++)
                    if (footprints[i]) footprints[i].gameObject.SetActive(false);
            }
        }

        public void Animate(float time)
        {
            if (!IsValid) return;
            Camera camera = Camera.main;
            Quaternion facing = camera ? camera.transform.rotation : Quaternion.identity;

            if (starGroup.activeSelf)
            {
                for (int i = 0; i < stars.Length; i++)
                {
                    float a = i * Mathf.PI * 2f / stars.Length + time * .22f;
                    Transform t = stars[i].transform;
                    t.localPosition = new Vector3(Mathf.Cos(a) * .42f,
                        .77f + (i % 3) * .39f + Mathf.Sin(time * 1.5f + i) * .07f,
                        Mathf.Sin(a) * .37f);
                    t.rotation = facing;
                    t.localScale = Vector3.one * (.105f + .035f * (1f + Mathf.Sin(time * 2.6f + i)) * .5f);
                }
            }

            if (heartGroup.activeSelf)
            {
                for (int i = 0; i < hearts.Length; i++)
                {
                    float phase = Mathf.Repeat(time * .32f + i * .25f, 1f);
                    Transform t = hearts[i].transform;
                    t.localPosition = new Vector3(
                        (i % 2 == 0 ? -1f : 1f) * (.24f + .08f * Mathf.Sin(time * 1.2f + i)),
                        1.0f + phase * .85f,
                        i % 2 == 0 ? -.14f : .22f);
                    t.rotation = facing;
                    t.localScale = Vector3.one * (i == 3 ? .085f : .13f);
                    SetAlpha(hearts[i], .85f * Mathf.Sin(phase * Mathf.PI));
                }
            }

            if (bubbleGroup.activeSelf)
            {
                for (int i = 0; i < bubbles.Length; i++)
                {
                    float phase = Mathf.Repeat(time * (.29f + .03f * (i % 3)) + i * .23f, 1f);
                    Transform t = bubbles[i].transform;
                    t.localPosition = new Vector3(
                        Mathf.Sin(time * .65f + i * 2.1f) * .35f,
                        .40f + phase * 1.65f,
                        Mathf.Cos(i * 2.3f) * .31f);
                    t.rotation = facing;
                    t.localScale = Vector3.one * (.14f + (i % 3) * .035f);
                    SetAlpha(bubbles[i], .75f * Mathf.Sin(phase * Mathf.PI));
                }
            }

            if (footprintGroup.activeSelf)
                AnimateFootprints(time);
        }

        private void AnimateFootprints(float time)
        {
            Vector3 position = model.position;
            if (!hasStepPosition)
            {
                lastStepPosition = position;
                hasStepPosition = true;
            }
            Vector3 move = position - lastStepPosition;
            move.y = 0f;
            float distance = move.magnitude;
            if (distance > 2f) lastStepPosition = position; // Teleport/spawn: no giant trail.
            else if (distance >= .38f)
            {
                Vector3 direction = move / distance;
                Vector3 sideways = Vector3.Cross(Vector3.up, direction);
                bool left = (nextFootprint & 1) == 0;
                Vector3 point = position + sideways * (left ? -.12f : .12f);
                float groundY = position.y;
                RaycastHit hit;
                if (Physics.Raycast(point + Vector3.up * .45f, Vector3.down, out hit, 1.6f)
                    && !hit.transform.IsChildOf(model))
                    groundY = hit.point.y;

                SpriteRenderer footprint = footprints[nextFootprint % footprints.Length];
                footprint.transform.position = new Vector3(point.x, groundY + .025f, point.z);
                float angle = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
                footprint.transform.rotation = Quaternion.Euler(0f, angle, 0f) * Quaternion.Euler(-90f, 0f, 0f);
                footprint.gameObject.SetActive(true);
                footprintBorn[nextFootprint % footprints.Length] = time;
                nextFootprint++;
                lastStepPosition = position;
            }
            for (int i = 0; i < footprints.Length; i++)
            {
                if (!footprints[i].gameObject.activeSelf) continue;
                float elapsed = time - footprintBorn[i];
                if (elapsed > 1.7f) footprints[i].gameObject.SetActive(false);
                else SetAlpha(footprints[i], .68f * Mathf.Clamp01(1f - elapsed / 1.7f));
            }
        }

        public void Destroy()
        {
            if (disposed) return;
            disposed = true;
            if (root) Object.Destroy(root.gameObject);
            if (footprintRoot) Object.Destroy(footprintRoot.gameObject);
            for (int i = 0; i < generatedSprites.Length; i++)
            {
                if (generatedSprites[i]) Object.Destroy(generatedSprites[i]);
                if (generatedTextures[i]) Object.Destroy(generatedTextures[i]);
            }
        }

        private static GameObject NewChild(Transform parent, string name)
        {
            var child = new GameObject(name);
            child.layer = AvatarPreviewLayer;
            child.transform.SetParent(parent, false);
            return child;
        }

        private static SpriteRenderer NewSprite(Transform parent, string name,
            Sprite sprite, Color color, float scale)
        {
            GameObject child = NewChild(parent, name);
            var renderer = child.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            renderer.color = color;
            renderer.sortingOrder = 20;
            child.transform.localScale = Vector3.one * scale;
            return renderer;
        }

        private static void SetAlpha(SpriteRenderer renderer, float alpha)
        {
            Color c = renderer.color;
            c.a = Mathf.Clamp01(alpha);
            renderer.color = c;
        }

        private Sprite MakeSprite(int type)
        {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.name = "CC Style Shop FX Sprite " + type;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    // Supersampling gives tidy edges, including on the small paw prints.
                    float alpha = 0f;
                    for (int oy = 0; oy < 2; oy++)
                        for (int ox = 0; ox < 2; ox++)
                        {
                            float nx = ((x + (ox + .5f) * .5f) / size * 2f - 1f);
                            float ny = ((y + (oy + .5f) * .5f) / size * 2f - 1f);
                            alpha += ShapeAlpha(type, nx, ny) * .25f;
                        }
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            generatedTextures[type] = texture;
            var sprite = Sprite.Create(texture, new Rect(0, 0, size, size),
                new Vector2(.5f, .5f), size);
            sprite.name = "CC Style Shop Sprite " + type;
            return sprite;
        }

        private static float ShapeAlpha(int type, float x, float y)
        {
            if (type == 0) // Filled five-point star with a thin cross-like glint.
            {
                float r = Mathf.Sqrt(x * x + y * y);
                float a = Mathf.Atan2(y, x) - Mathf.PI * .5f;
                float sector = Mathf.Repeat(a + Mathf.PI * 2f, Mathf.PI * .4f);
                float edge = Mathf.Lerp(.35f, .85f,
                    Mathf.Abs(sector - Mathf.PI * .2f) / (Mathf.PI * .2f));
                return r < edge ? 1f : 0f;
            }
            if (type == 1) // Heart silhouette, no circular halo.
            {
                float xx = x * 1.55f;
                float yy = y * 1.55f + .12f;
                float baseTerm = xx * xx + yy * yy - 1f;
                return baseTerm * baseTerm * baseTerm - xx * xx * yy * yy * yy <= 0f ? 1f : 0f;
            }
            if (type == 2) // Paw: central pad + four toe beans.
            {
                if (Ellipse(x, y, 0f, -.29f, .40f, .28f)) return 1f;
                if (Ellipse(x, y, -.36f, .15f, .17f, .21f)) return 1f;
                if (Ellipse(x, y, -.13f, .39f, .16f, .23f)) return 1f;
                if (Ellipse(x, y, .18f, .37f, .16f, .23f)) return 1f;
                if (Ellipse(x, y, .39f, .09f, .16f, .20f)) return 1f;
                return 0f;
            }
            // Bubble: transparent translucent circle with a white rim and glint.
            float d = Mathf.Sqrt(x * x + y * y);
            if (d > .85f) return 0f;
            float rim = Mathf.Clamp01(1f - Mathf.Abs(d - .76f) / .09f);
            bool glint = Ellipse(x, y, -.30f, .37f, .13f, .20f);
            return Mathf.Clamp01(.09f + rim * .70f + (glint ? .65f : 0f));
        }

        private static bool Ellipse(float x, float y, float cx, float cy, float rx, float ry)
        {
            float dx = (x - cx) / rx;
            float dy = (y - cy) / ry;
            return dx * dx + dy * dy <= 1f;
        }
    }
}
