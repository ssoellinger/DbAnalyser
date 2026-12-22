-- ============================================================
-- Test data for DbAnalyser Code IDE features (PostgreSQL)
-- Covers: indent guides, folding, click-through, references,
--         bracket colors, outline, parameters, dependencies
-- ============================================================

-- ── Tables ──────────────────────────────────────────────────

CREATE TABLE IF NOT EXISTS public.customer (
    customer_id SERIAL PRIMARY KEY,
    first_name VARCHAR(100) NOT NULL,
    last_name VARCHAR(100) NOT NULL,
    email VARCHAR(255) UNIQUE,
    phone VARCHAR(50),
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    is_active BOOLEAN DEFAULT TRUE
);

CREATE TABLE IF NOT EXISTS public.product (
    product_id SERIAL PRIMARY KEY,
    product_name VARCHAR(200) NOT NULL,
    category VARCHAR(100),
    price NUMERIC(10, 2) NOT NULL,
    stock_quantity INTEGER DEFAULT 0,
    is_discontinued BOOLEAN DEFAULT FALSE,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS public.order_header (
    order_id SERIAL PRIMARY KEY,
    customer_id INTEGER NOT NULL REFERENCES public.customer(customer_id),
    order_date TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    status VARCHAR(50) DEFAULT 'pending',
    total_amount NUMERIC(12, 2) DEFAULT 0,
    shipping_address TEXT,
    notes TEXT
);

CREATE TABLE IF NOT EXISTS public.order_line (
    line_id SERIAL PRIMARY KEY,
    order_id INTEGER NOT NULL REFERENCES public.order_header(order_id),
    product_id INTEGER NOT NULL REFERENCES public.product(product_id),
    quantity INTEGER NOT NULL DEFAULT 1,
    unit_price NUMERIC(10, 2) NOT NULL,
    discount_pct NUMERIC(5, 2) DEFAULT 0,
    line_total NUMERIC(12, 2) GENERATED ALWAYS AS (quantity * unit_price * (1 - discount_pct / 100)) STORED
);

CREATE TABLE IF NOT EXISTS public.inventory_log (
    log_id SERIAL PRIMARY KEY,
    product_id INTEGER REFERENCES public.product(product_id),
    change_qty INTEGER NOT NULL,
    reason VARCHAR(100),
    logged_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    logged_by VARCHAR(100)
);

CREATE TABLE IF NOT EXISTS public.audit_trail (
    audit_id SERIAL PRIMARY KEY,
    table_name VARCHAR(100),
    record_id INTEGER,
    action VARCHAR(20),
    old_data JSONB,
    new_data JSONB,
    changed_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    changed_by VARCHAR(100) DEFAULT CURRENT_USER
);

-- ── Views (tests click-through, references, folding) ────────

CREATE OR REPLACE VIEW public.v_customer_summary AS
SELECT
    c.customer_id,
    c.first_name || ' ' || c.last_name AS full_name,
    c.email,
    c.is_active,
    COUNT(DISTINCT oh.order_id) AS total_orders,
    COALESCE(SUM(oh.total_amount), 0) AS lifetime_value,
    MAX(oh.order_date) AS last_order_date,
    CASE
        WHEN MAX(oh.order_date) > CURRENT_TIMESTAMP - INTERVAL '30 days' THEN 'active'
        WHEN MAX(oh.order_date) > CURRENT_TIMESTAMP - INTERVAL '90 days' THEN 'recent'
        WHEN MAX(oh.order_date) IS NOT NULL THEN 'dormant'
        ELSE 'never_ordered'
    END AS engagement_level
FROM public.customer c
LEFT JOIN public.order_header oh ON oh.customer_id = c.customer_id
GROUP BY c.customer_id, c.first_name, c.last_name, c.email, c.is_active;

CREATE OR REPLACE VIEW public.v_order_details AS
SELECT
    oh.order_id,
    oh.order_date,
    oh.status,
    c.first_name || ' ' || c.last_name AS customer_name,
    c.email AS customer_email,
    p.product_name,
    p.category,
    ol.quantity,
    ol.unit_price,
    ol.discount_pct,
    ol.line_total,
    oh.total_amount AS order_total
FROM public.order_header oh
JOIN public.customer c ON c.customer_id = oh.customer_id
JOIN public.order_line ol ON ol.order_id = oh.order_id
JOIN public.product p ON p.product_id = ol.product_id;

/*
 * Complex view with subqueries and CTEs
 * Tests: multi-line comment folding, CTE folding, nested parens
 */
CREATE OR REPLACE VIEW public.v_product_analytics AS
WITH monthly_sales AS (
    SELECT
        p.product_id,
        DATE_TRUNC('month', oh.order_date) AS sale_month,
        SUM(ol.quantity) AS qty_sold,
        SUM(ol.line_total) AS revenue
    FROM public.order_line ol
    JOIN public.order_header oh ON oh.order_id = ol.order_id
    JOIN public.product p ON p.product_id = ol.product_id
    WHERE oh.status != 'cancelled'
    GROUP BY p.product_id, DATE_TRUNC('month', oh.order_date)
),
product_ranks AS (
    SELECT
        product_id,
        SUM(qty_sold) AS total_qty,
        SUM(revenue) AS total_revenue,
        RANK() OVER (ORDER BY SUM(revenue) DESC) AS revenue_rank,
        RANK() OVER (ORDER BY SUM(qty_sold) DESC) AS volume_rank
    FROM monthly_sales
    GROUP BY product_id
)
SELECT
    p.product_id,
    p.product_name,
    p.category,
    p.price,
    p.stock_quantity,
    COALESCE(pr.total_qty, 0) AS total_sold,
    COALESCE(pr.total_revenue, 0) AS total_revenue,
    pr.revenue_rank,
    pr.volume_rank,
    CASE
        WHEN p.stock_quantity = 0 AND NOT p.is_discontinued THEN 'out_of_stock'
        WHEN p.stock_quantity < 10 THEN 'low_stock'
        WHEN p.is_discontinued THEN 'discontinued'
        ELSE 'available'
    END AS availability_status
FROM public.product p
LEFT JOIN product_ranks pr ON pr.product_id = p.product_id;

-- ── Functions (tests parameters, folding, indent guides) ────

/*
 * Scalar function: calculate order total with tax
 * Tests: parameter bar, BEGIN/END folding, deep indentation
 */
CREATE OR REPLACE FUNCTION public.fn_calculate_order_total(
    p_order_id INTEGER,
    p_tax_rate NUMERIC DEFAULT 0.08,
    p_include_discount BOOLEAN DEFAULT TRUE
)
RETURNS NUMERIC
LANGUAGE plpgsql
AS $$
DECLARE
    v_subtotal NUMERIC := 0;
    v_discount NUMERIC := 0;
    v_total NUMERIC;
    v_line RECORD;
BEGIN
    /* Calculate subtotal from all order lines */
    FOR v_line IN (
        SELECT
            ol.quantity,
            ol.unit_price,
            ol.discount_pct
        FROM public.order_line ol
        WHERE ol.order_id = p_order_id
    )
    LOOP
        IF p_include_discount THEN
            v_subtotal := v_subtotal + (
                v_line.quantity * v_line.unit_price * (1 - v_line.discount_pct / 100)
            );
        ELSE
            v_subtotal := v_subtotal + (v_line.quantity * v_line.unit_price);
        END IF;
    END LOOP;

    -- Apply tax
    v_total := v_subtotal * (1 + p_tax_rate);

    RETURN ROUND(v_total, 2);
END;
$$;

/*
 * Table-returning function: get customer order history
 * Tests: multiple parameters, RETURNS TABLE, complex body
 */
CREATE OR REPLACE FUNCTION public.fn_customer_order_history(
    p_customer_id INTEGER,
    p_from_date TIMESTAMP DEFAULT NULL,
    p_to_date TIMESTAMP DEFAULT NULL,
    p_status VARCHAR DEFAULT NULL
)
RETURNS TABLE (
    order_id INTEGER,
    order_date TIMESTAMP,
    status VARCHAR,
    item_count BIGINT,
    total_amount NUMERIC
)
LANGUAGE plpgsql
AS $$
BEGIN
    RETURN QUERY
    SELECT
        oh.order_id,
        oh.order_date,
        oh.status::VARCHAR,
        COUNT(ol.line_id) AS item_count,
        COALESCE(SUM(ol.line_total), 0) AS total_amount
    FROM public.order_header oh
    LEFT JOIN public.order_line ol ON ol.order_id = oh.order_id
    WHERE oh.customer_id = p_customer_id
        AND (p_from_date IS NULL OR oh.order_date >= p_from_date)
        AND (p_to_date IS NULL OR oh.order_date <= p_to_date)
        AND (p_status IS NULL OR oh.status = p_status)
    GROUP BY oh.order_id, oh.order_date, oh.status
    ORDER BY oh.order_date DESC;
END;
$$;

/*
 * Complex function with nested logic
 * Tests: deep indentation, nested IF/ELSE, CASE, multiple blocks
 */
CREATE OR REPLACE FUNCTION public.fn_process_order(
    p_customer_id INTEGER,
    p_product_ids INTEGER[],
    p_quantities INTEGER[],
    OUT p_order_id INTEGER,
    OUT p_message TEXT
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_idx INTEGER;
    v_product RECORD;
    v_order_total NUMERIC := 0;
    v_customer_exists BOOLEAN;
    v_line_total NUMERIC;
BEGIN
    -- Validate customer
    SELECT EXISTS(
        SELECT 1 FROM public.customer
        WHERE customer_id = p_customer_id AND is_active = TRUE
    ) INTO v_customer_exists;

    IF NOT v_customer_exists THEN
        p_order_id := NULL;
        p_message := 'Customer not found or inactive';
        RETURN;
    END IF;

    -- Validate arrays match
    IF array_length(p_product_ids, 1) != array_length(p_quantities, 1) THEN
        p_order_id := NULL;
        p_message := 'Product IDs and quantities arrays must match';
        RETURN;
    END IF;

    -- Create order header
    INSERT INTO public.order_header (customer_id, status)
    VALUES (p_customer_id, 'pending')
    RETURNING order_header.order_id INTO p_order_id;

    -- Process each line item
    FOR v_idx IN 1..array_length(p_product_ids, 1)
    LOOP
        SELECT *
        INTO v_product
        FROM public.product
        WHERE product_id = p_product_ids[v_idx];

        IF NOT FOUND THEN
            p_message := 'Product not found: ' || p_product_ids[v_idx];
            RETURN;
        END IF;

        IF v_product.is_discontinued THEN
            p_message := 'Product discontinued: ' || v_product.product_name;
            RETURN;
        END IF;

        IF v_product.stock_quantity < p_quantities[v_idx] THEN
            p_message := 'Insufficient stock for: ' || v_product.product_name
                || ' (available: ' || v_product.stock_quantity
                || ', requested: ' || p_quantities[v_idx] || ')';
            RETURN;
        END IF;

        -- Calculate line total
        v_line_total := p_quantities[v_idx] * v_product.price;

        -- Insert order line
        INSERT INTO public.order_line (order_id, product_id, quantity, unit_price)
        VALUES (p_order_id, p_product_ids[v_idx], p_quantities[v_idx], v_product.price);

        -- Update stock
        UPDATE public.product
        SET stock_quantity = stock_quantity - p_quantities[v_idx]
        WHERE product_id = p_product_ids[v_idx];

        -- Log inventory change
        INSERT INTO public.inventory_log (product_id, change_qty, reason, logged_by)
        VALUES (
            p_product_ids[v_idx],
            -p_quantities[v_idx],
            'Order #' || p_order_id,
            CURRENT_USER
        );

        v_order_total := v_order_total + v_line_total;
    END LOOP;

    -- Update order total
    UPDATE public.order_header
    SET total_amount = v_order_total
    WHERE order_id = p_order_id;

    p_message := 'Order created successfully. Total: $' || ROUND(v_order_total, 2);

EXCEPTION
    WHEN OTHERS THEN
        p_order_id := NULL;
        p_message := 'Error processing order: ' || SQLERRM;
END;
$$;

/*
 * Analytics function with window functions and deep nesting
 * Tests: bracket colorization with many nesting levels
 */
CREATE OR REPLACE FUNCTION public.fn_sales_report(
    p_from_date TIMESTAMP DEFAULT CURRENT_TIMESTAMP - INTERVAL '1 year',
    p_to_date TIMESTAMP DEFAULT CURRENT_TIMESTAMP
)
RETURNS TABLE (
    category VARCHAR,
    total_orders BIGINT,
    total_revenue NUMERIC,
    avg_order_value NUMERIC,
    best_seller VARCHAR,
    pct_of_total NUMERIC
)
LANGUAGE plpgsql
AS $$
BEGIN
    RETURN QUERY
    WITH category_stats AS (
        SELECT
            p.category,
            COUNT(DISTINCT oh.order_id) AS total_orders,
            SUM(ol.line_total) AS total_revenue,
            AVG(ol.line_total) AS avg_line_value
        FROM public.order_line ol
        JOIN public.order_header oh ON oh.order_id = ol.order_id
        JOIN public.product p ON p.product_id = ol.product_id
        WHERE oh.order_date BETWEEN p_from_date AND p_to_date
            AND oh.status NOT IN ('cancelled', 'returned')
        GROUP BY p.category
    ),
    best_sellers AS (
        SELECT DISTINCT ON (p.category)
            p.category,
            p.product_name,
            SUM(ol.quantity) AS qty
        FROM public.order_line ol
        JOIN public.order_header oh ON oh.order_id = ol.order_id
        JOIN public.product p ON p.product_id = ol.product_id
        WHERE oh.order_date BETWEEN p_from_date AND p_to_date
        GROUP BY p.category, p.product_name
        ORDER BY p.category, SUM(ol.quantity) DESC
    ),
    grand_total AS (
        SELECT SUM(total_revenue) AS grand_revenue
        FROM category_stats
    )
    SELECT
        cs.category::VARCHAR,
        cs.total_orders,
        ROUND(cs.total_revenue, 2),
        ROUND(cs.total_revenue / NULLIF(cs.total_orders, 0), 2),
        bs.product_name::VARCHAR,
        ROUND((cs.total_revenue / NULLIF(gt.grand_revenue, 0)) * 100, 1)
    FROM category_stats cs
    LEFT JOIN best_sellers bs ON bs.category = cs.category
    CROSS JOIN grand_total gt
    ORDER BY cs.total_revenue DESC;
END;
$$;

-- ── Triggers (tests trigger detection, folding) ─────────────

CREATE OR REPLACE FUNCTION public.trg_fn_audit_customer()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        INSERT INTO public.audit_trail (table_name, record_id, action, new_data)
        VALUES ('customer', NEW.customer_id, 'INSERT', to_jsonb(NEW));
        RETURN NEW;
    ELSIF TG_OP = 'UPDATE' THEN
        INSERT INTO public.audit_trail (table_name, record_id, action, old_data, new_data)
        VALUES ('customer', NEW.customer_id, 'UPDATE', to_jsonb(OLD), to_jsonb(NEW));
        RETURN NEW;
    ELSIF TG_OP = 'DELETE' THEN
        INSERT INTO public.audit_trail (table_name, record_id, action, old_data)
        VALUES ('customer', OLD.customer_id, 'DELETE', to_jsonb(OLD));
        RETURN OLD;
    END IF;
    RETURN NULL;
END;
$$;

DROP TRIGGER IF EXISTS trg_customer_audit ON public.customer;
CREATE TRIGGER trg_customer_audit
    AFTER INSERT OR UPDATE OR DELETE ON public.customer
    FOR EACH ROW EXECUTE FUNCTION public.trg_fn_audit_customer();

CREATE OR REPLACE FUNCTION public.trg_fn_update_order_total()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
DECLARE
    v_new_total NUMERIC;
BEGIN
    SELECT COALESCE(SUM(
        quantity * unit_price * (1 - discount_pct / 100)
    ), 0)
    INTO v_new_total
    FROM public.order_line
    WHERE order_id = COALESCE(NEW.order_id, OLD.order_id);

    UPDATE public.order_header
    SET total_amount = v_new_total
    WHERE order_id = COALESCE(NEW.order_id, OLD.order_id);

    RETURN COALESCE(NEW, OLD);
END;
$$;

DROP TRIGGER IF EXISTS trg_order_line_total ON public.order_line;
CREATE TRIGGER trg_order_line_total
    AFTER INSERT OR UPDATE OR DELETE ON public.order_line
    FOR EACH ROW EXECUTE FUNCTION public.trg_fn_update_order_total();

CREATE OR REPLACE FUNCTION public.trg_fn_log_inventory_change()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    IF NEW.stock_quantity != OLD.stock_quantity THEN
        INSERT INTO public.inventory_log (
            product_id, change_qty, reason, logged_by
        )
        VALUES (
            NEW.product_id,
            NEW.stock_quantity - OLD.stock_quantity,
            'Direct stock update',
            CURRENT_USER
        );
    END IF;
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_product_stock_log ON public.product;
CREATE TRIGGER trg_product_stock_log
    AFTER UPDATE OF stock_quantity ON public.product
    FOR EACH ROW EXECUTE FUNCTION public.trg_fn_log_inventory_change();

-- ── Sample Data ─────────────────────────────────────────────

INSERT INTO public.customer (first_name, last_name, email, phone) VALUES
    ('John', 'Smith', 'john.smith@example.com', '+1-555-0101'),
    ('Jane', 'Doe', 'jane.doe@example.com', '+1-555-0102'),
    ('Bob', 'Wilson', 'bob.wilson@example.com', '+1-555-0103'),
    ('Alice', 'Brown', 'alice.brown@example.com', '+1-555-0104'),
    ('Charlie', 'Davis', 'charlie.davis@example.com', '+1-555-0105'),
    ('Eva', 'Miller', 'eva.miller@example.com', '+1-555-0106'),
    ('Frank', 'Garcia', NULL, '+1-555-0107'),
    ('Grace', 'Martinez', 'grace.m@example.com', NULL)
ON CONFLICT (email) DO NOTHING;

INSERT INTO public.product (product_name, category, price, stock_quantity) VALUES
    ('Laptop Pro 15', 'Electronics', 1299.99, 50),
    ('Wireless Mouse', 'Electronics', 29.99, 200),
    ('USB-C Hub', 'Electronics', 49.99, 150),
    ('Standing Desk', 'Furniture', 599.99, 25),
    ('Ergonomic Chair', 'Furniture', 449.99, 30),
    ('Desk Lamp', 'Furniture', 79.99, 100),
    ('Notebook Set', 'Stationery', 14.99, 500),
    ('Premium Pen', 'Stationery', 24.99, 300),
    ('Whiteboard', 'Office', 199.99, 40),
    ('Webcam HD', 'Electronics', 89.99, 75),
    ('Monitor 27"', 'Electronics', 399.99, 35),
    ('Keyboard Mechanical', 'Electronics', 129.99, 120)
ON CONFLICT DO NOTHING;

-- Create some orders
DO $$
DECLARE
    v_order_id INTEGER;
BEGIN
    -- Order 1: John buys electronics
    INSERT INTO public.order_header (customer_id, order_date, status)
    VALUES (1, CURRENT_TIMESTAMP - INTERVAL '5 days', 'completed')
    RETURNING order_id INTO v_order_id;

    INSERT INTO public.order_line (order_id, product_id, quantity, unit_price) VALUES
        (v_order_id, 1, 1, 1299.99),
        (v_order_id, 2, 2, 29.99),
        (v_order_id, 3, 1, 49.99);

    -- Order 2: Jane buys furniture
    INSERT INTO public.order_header (customer_id, order_date, status)
    VALUES (2, CURRENT_TIMESTAMP - INTERVAL '3 days', 'shipped')
    RETURNING order_id INTO v_order_id;

    INSERT INTO public.order_line (order_id, product_id, quantity, unit_price) VALUES
        (v_order_id, 4, 1, 599.99),
        (v_order_id, 5, 1, 449.99),
        (v_order_id, 6, 2, 79.99);

    -- Order 3: Bob buys mixed items
    INSERT INTO public.order_header (customer_id, order_date, status)
    VALUES (3, CURRENT_TIMESTAMP - INTERVAL '1 day', 'pending')
    RETURNING order_id INTO v_order_id;

    INSERT INTO public.order_line (order_id, product_id, quantity, unit_price, discount_pct) VALUES
        (v_order_id, 10, 1, 89.99, 10),
        (v_order_id, 11, 2, 399.99, 5),
        (v_order_id, 12, 1, 129.99, 0),
        (v_order_id, 7, 5, 14.99, 0);

    -- Order 4: Alice - cancelled order
    INSERT INTO public.order_header (customer_id, order_date, status)
    VALUES (4, CURRENT_TIMESTAMP - INTERVAL '10 days', 'cancelled')
    RETURNING order_id INTO v_order_id;

    INSERT INTO public.order_line (order_id, product_id, quantity, unit_price) VALUES
        (v_order_id, 8, 10, 24.99);

    -- Order 5: Charlie - old order
    INSERT INTO public.order_header (customer_id, order_date, status)
    VALUES (5, CURRENT_TIMESTAMP - INTERVAL '120 days', 'completed')
    RETURNING order_id INTO v_order_id;

    INSERT INTO public.order_line (order_id, product_id, quantity, unit_price) VALUES
        (v_order_id, 9, 1, 199.99),
        (v_order_id, 6, 1, 79.99);
END;
$$;
