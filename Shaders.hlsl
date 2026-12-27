// LiquidDock - todos los efectos trabajan en pixeles de la ventana.
cbuffer Item : register(b0)
{
    float4 View;    // ancho, alto, hayFondo, escalaDpi
    float4 Rect;    // cuadro a dibujar: x, y, w, h
    float4 Color;   // color premultiplicado (imagenes y solidos)
    float4 Shape;   // centro x, centro y, semiancho, semialto
    float4 P1;      // radio, bisel, refraccion, mezcla nitido(0)/desenfocado(1)
    float4 P2;      // radio sombra, alfa sombra, saturacion, brillo especular
    float4 Tint;    // rgb + cantidad
    float4 P3;      // flecha x, flecha y (punta), semiancho flecha, opacidad
};
Texture2D Tex0 : register(t0);   // fondo nitido / imagen
Texture2D Tex1 : register(t1);   // fondo desenfocado
SamplerState Smp : register(s0);

struct VSOut { float4 pos : SV_Position; float2 px : TEXCOORD0; float2 uv : TEXCOORD1; };

VSOut VSQuad(uint id : SV_VertexID)
{
    VSOut o;
    float2 c = float2(id & 1, id >> 1);
    o.uv = c;
    o.px = Rect.xy + c * Rect.zw;
    float2 n = o.px / View.xy * 2 - 1;
    o.pos = float4(n.x, -n.y, 0, 1);
    return o;
}

// ---------- Desenfoque gaussiano separable (a media resolucion) ----------
float4 Blur(float2 uv, float2 dir)
{
    float4 sum = 0; float w = 0;
    [unroll] for (int i = -8; i <= 8; i++)
    {
        float k = exp(-(i * i) / 24.0);
        sum += Tex0.SampleLevel(Smp, uv + dir * i, 0) * k;
        w += k;
    }
    return sum / w;
}
// Solo se procesa la zona que ocupa el vidrio: la coordenada sale del pixel, no del cuadro
float4 PSBlurH(VSOut i) : SV_Target { return Blur(i.px / View.xy, float2(1.0 / View.x, 0)); }
float4 PSBlurV(VSOut i) : SV_Target { return Blur(i.px / View.xy, float2(0, 1.0 / View.y)); }

// ---------- Formas ----------
// Esquina de curvatura continua (norma 2.35 en lugar de un circulo perfecto)
float sdBox(float2 p, float2 c, float2 h, float r)
{
    float2 q = abs(p - c) - h + r;
    float2 m = max(q, 0.0001);
    const float n = 2.35;
    return min(max(q.x, q.y), 0) + pow(pow(m.x, n) + pow(m.y, n), 1 / n) - r;
}
float smin(float a, float b, float k)
{
    float h = saturate(0.5 + 0.5 * (b - a) / k);
    return lerp(b, a, h) - k * h * (1 - h);
}
float sdShape(float2 p)
{
    float d = sdBox(p, Shape.xy, Shape.zw, P1.x);
    if (P3.z > 0)
    {
        float2 q = p - P3.xy;                         // Color.x: punta hacia abajo (0), izquierda (1) o derecha (2)
        float up = Color.x < 0.5 ? -q.y : Color.x < 1.5 ? q.x : -q.x;
        float side = Color.x < 0.5 ? q.x : q.y;
        float t = max((abs(side) - up) * 0.7071, up - P3.z * 1.6);
        d = smin(d, t + 1.5 * View.w, 5 * View.w);
    }
    return d;
}

// ---------- Liquid Glass ----------
float4 Glass(VSOut i, uniform bool lite)
{
    float s = View.w;
    float2 p = i.px;
    float d = sdShape(p);

    // Sombra proyectada
    float ds = sdShape(p - float2(0, P2.x * 0.28));
    float sh = P2.y * exp(-pow(max(ds, 0) / P2.x * 1.9, 1.35)) * smoothstep(P2.x * 1.6, P2.x, ds);

    float cov = saturate(0.5 - d);
    float3 col = 0;
    float alpha = 1;
    if (cov > 0)
    {
        float depth = max(-d, 0);
        float bezel = P1.y;
        float2 g = 0, disp = 0;
        float u = 0;
        // El centro es plano: la optica del borde solo se calcula cerca del canto
        [branch] if (depth < max(bezel, 22 * s))
        {
        const float e = 1.0;
        g = float2(sdShape(p + float2(e, 0)) - sdShape(p - float2(e, 0)),
                          sdShape(p + float2(0, e)) - sdShape(p - float2(0, e)));
        g = g / max(length(g), 1e-4);

        u = 1 - saturate(depth / bezel);

        // Perfil convexo tipo "squircle": altura y pendiente de la superficie
        float u4 = u * u * u * u;
        float h = pow(max(1 - u4, 0), 0.25);
        float slope = u * u * u / pow(max(1 - u4, 0.03), 0.75);

        // Refraccion de Snell (indice 1.5) del rayo que mira la pantalla de frente
        float3 N = normalize(float3(g * slope, 1));
        float3 R = refract(float3(0, 0, -1), N, 1 / 1.5);
        disp = R.xy / max(-R.z, 0.25) * (0.35 + 0.65 * h) * P1.z;
        }

        if (View.z > 0.5)
        {
            if (lite)
                col = Tex1.SampleLevel(Smp, (p + disp) / View.xy, 0).rgb;      // una lectura en lugar de seis
            else
            {
            // Dispersion cromatica: cada canal se desvia un poco distinto
            float2 uvR = (p + disp * 0.93) / View.xy;
            float2 uvG = (p + disp) / View.xy;
            float2 uvB = (p + disp * 1.08) / View.xy;
            float3 sharp = float3(Tex0.SampleLevel(Smp, uvR, 0).r, Tex0.SampleLevel(Smp, uvG, 0).g, Tex0.SampleLevel(Smp, uvB, 0).b);
            float3 soft  = float3(Tex1.SampleLevel(Smp, uvR, 0).r, Tex1.SampleLevel(Smp, uvG, 0).g, Tex1.SampleLevel(Smp, uvB, 0).b);
            // (donde la lente comprime mucho la imagen se usa la version suave para evitar dientes de sierra)
            float comp = smoothstep(0.30, 0.75, u);
            col = lerp(sharp, soft, saturate(P1.w + (1 - P1.w) * comp));
            }
            float l = dot(col, float3(0.2126, 0.7152, 0.0722));
            col = saturate(lerp(l.xxx, col, P2.z));
            col = lerp(col, Tint.rgb, Tint.a);
        }
        else { col = Tint.rgb; alpha = 0.72; }

        // Luz: principal arriba-izquierda, rebote abajo-derecha
        float nl = dot(g, normalize(float2(-0.55, -0.83)));
        float dir = nl > 0 ? pow(nl, 1.6) : 0.62 * pow(-nl, 2.2);
        float rim = smoothstep(1.9 * s, 0.5 * s, depth);
        float glow = exp(-depth / (4.5 * s));
        float spec = P2.w * (rim * (0.16 + 0.84 * dir) + glow * 0.17 * dir);
        col *= 1 - 0.10 * glow * (1 - dir);           // oclusion sutil del canto
        col = saturate(col + spec);
        // Reflejo ambiental muy leve en la mitad superior
        col += 0.030 * P2.w * saturate(1 - (p.y - (Shape.y - Shape.w)) / Shape.w);
    }

    float a = cov * alpha;
    return float4(saturate(col) * a, a + sh * (1 - cov)) * P3.w;
}

float4 PSGlass(VSOut i) : SV_Target { return Glass(i, false); }
float4 PSGlassLite(VSOut i) : SV_Target { return Glass(i, true); }

// ---------- Imagen (iconos, textos) ----------
float4 PSImage(VSOut i) : SV_Target { return Tex0.Sample(Smp, i.uv) * Color; }

// ---------- Rectangulo solido redondeado ----------
float4 PSSolid(VSOut i) : SV_Target
{
    return Color * saturate(0.5 - sdBox(i.px, Shape.xy, Shape.zw, P1.x));
}
// Se vuelve claro u oscuro segun lo que haya detras (puntos y separador)
float4 PSAdaptive(VSOut i) : SV_Target
{
    float cov = saturate(0.5 - sdBox(i.px, Shape.xy, Shape.zw, P1.x));
    float3 b = View.z > 0.5 ? Tex1.SampleLevel(Smp, Shape.xy / View.xy, 0).rgb : Tint.rgb;
    float l = dot(lerp(b, Tint.rgb, Tint.a), float3(0.2126, 0.7152, 0.0722));
    float k = smoothstep(0.50, 0.62, l);
    return float4(lerp(1.0, 0.06, k).xxx, 1) * Color.a * cov;
}
