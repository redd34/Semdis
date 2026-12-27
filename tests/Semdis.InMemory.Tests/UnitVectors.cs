using System.Numerics.Tensors;

namespace Semdis.InMemory.Tests;

/// <summary>Synthetic unit vectors for the vector index tests.</summary>
internal static class UnitVectors
{
    /// <summary>A vector in a random direction.</summary>
    public static float[] Noise(Random random, int dimensions)
    {
        float[] vector = new float[dimensions];
        for (int i = 0; i < dimensions; i++)
        {
            vector[i] = (random.NextSingle() + random.NextSingle() + random.NextSingle()) - 1.5f;
        }

        return Normalized(vector);
    }

    /// <summary>A unit vector close to <paramref name="topic"/>: <paramref name="distance"/> is how much noise is mixed in.</summary>
    public static float[] Near(Random random, float[] topic, float distance)
    {
        float[] vector = Scaled(Noise(random, topic.Length), distance);
        TensorPrimitives.Add(vector, topic, vector);
        return Normalized(vector);
    }

    public static float[] Scaled(float[] vector, float factor)
    {
        float[] result = new float[vector.Length];
        TensorPrimitives.Multiply(vector, factor, result);
        return result;
    }

    public static float[] Normalized(float[] vector)
    {
        TensorPrimitives.Divide(vector, TensorPrimitives.Norm(vector), vector);
        return vector;
    }
}
